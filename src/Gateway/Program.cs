using System.Net.Http.Json;
using System.Text.Encodings.Web;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient("store", client =>
{
    client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("STORE_URL") ?? "http://localhost:5001");
    client.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddHttpClient("analyze", client =>
{
    client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("ANALYZE_URL") ?? "http://localhost:5002");
    client.Timeout = TimeSpan.FromSeconds(10);
});
var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/submissions", async (HttpRequest request, IHttpClientFactory factory) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest(new { error = "Ожидается multipart/form-data" });

    var form = await request.ReadFormAsync();
    var student = form["student"].ToString().Trim();
    var assignment = form["assignment"].ToString().Trim();
    var file = form.Files.GetFile("file");

    if (student.Length == 0 || assignment.Length == 0 || file is null)
        return Results.BadRequest(new { error = "Нужны student, assignment и file" });

    if (file.Length > 10 * 1024 * 1024)
        return Results.BadRequest(new { error = "Файл должен быть не больше 10 МБ" });

    Submission? saved;
    try
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(student), "student");
        content.Add(new StringContent(assignment), "assignment");
        content.Add(new StreamContent(file.OpenReadStream()), "file", file.FileName);

        var store = factory.CreateClient("store");
        using var response = await store.PostAsync("/artifacts", content);
        if (!response.IsSuccessStatusCode)
            return Error("Сервис хранения не смог сохранить файл", 502);

        saved = await response.Content.ReadFromJsonAsync<Submission>();
        if (saved is null)
            return Error("Сервис хранения вернул пустой ответ", 502);
    }
    catch (HttpRequestException)
    {
        return Error("Сервис хранения недоступен", 503);
    }
    catch (TaskCanceledException)
    {
        return Error("Время ожидания сервиса хранения истекло", 504);
    }

    try
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(saved.Id.ToString()), "submissionId");
        content.Add(new StringContent(student), "student");
        content.Add(new StringContent(assignment), "assignment");
        content.Add(new StreamContent(file.OpenReadStream()), "file", file.FileName);

        var analyze = factory.CreateClient("analyze");
        using var response = await analyze.PostAsync("/reports", content);
        if (!response.IsSuccessStatusCode)
            return Error($"Файл сохранён ({saved.Id}), но анализ не завершился", 502);

        var report = await response.Content.ReadFromJsonAsync<BuildReport>();
        if (report is null)
            return Error($"Файл сохранён ({saved.Id}), но отчёт не получен", 502);

        return Results.Created($"/reports/{saved.Id}", new { submission = saved, report });
    }
    catch (HttpRequestException)
    {
        return Error($"Файл сохранён ({saved.Id}), но сервис анализа недоступен", 503);
    }
    catch (TaskCanceledException)
    {
        return Error($"Файл сохранён ({saved.Id}), но сервис анализа не ответил вовремя", 504);
    }
});

app.MapGet("/reports/{id:guid}", async (Guid id, IHttpClientFactory factory) =>
{
    try
    {
        var analyze = factory.CreateClient("analyze");
        using var response = await analyze.GetAsync($"/reports/{id}");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return Results.NotFound(new { error = "Отчёт не найден" });
        if (!response.IsSuccessStatusCode)
            return Error("Ошибка сервиса анализа", 502);

        var report = await response.Content.ReadFromJsonAsync<BuildReport>();
        return report is null ? Error("Отчёт пустой", 502) : Results.Ok(report);
    }
    catch (HttpRequestException)
    {
        return Error("Сервис анализа недоступен", 503);
    }
    catch (TaskCanceledException)
    {
        return Error("Время ожидания сервиса анализа истекло", 504);
    }
});

app.MapGet("/submissions/{id:guid}/artifact", async (Guid id, IHttpClientFactory factory) =>
{
    try
    {
        var store = factory.CreateClient("store");
        using var response = await store.GetAsync($"/artifacts/{id}");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return Results.NotFound(new { error = "Файл не найден" });
        if (!response.IsSuccessStatusCode)
            return Error("Ошибка сервиса хранения", 502);

        var bytes = await response.Content.ReadAsByteArrayAsync();
        var fileName = response.Content.Headers.ContentDisposition?.FileNameStar ??
            response.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? "artifact";
        return Results.File(bytes, "application/octet-stream", fileName);
    }
    catch (HttpRequestException)
    {
        return Error("Сервис хранения недоступен", 503);
    }
    catch (TaskCanceledException)
    {
        return Error("Время ожидания сервиса хранения истекло", 504);
    }
});

app.MapGet("/assignments/{assignment}/reports", async (string assignment, IHttpClientFactory factory) =>
{
    var (summary, error) = await LoadSummary(assignment, factory);
    return error ?? Results.Ok(summary);
});

app.MapGet("/assignments/{assignment}/reports/view", async (string assignment, IHttpClientFactory factory) =>
{
    var (summary, error) = await LoadSummary(assignment, factory);
    if (error is not null)
        return error;

    var rows = string.Join("", summary!.Reports.Select(x =>
    {
        var status = x.Status == "passed" ? "Успешно" :
            x.Status == "failed" ? "Не пройдено" : "Ожидание";
        var color = x.Status == "passed" ? "#18794e" :
            x.Status == "failed" ? "#b42318" : "#856404";
        return $"<tr><td>{HtmlEncoder.Default.Encode(x.Student)}</td>" +
               $"<td>{HtmlEncoder.Default.Encode(x.FileName)}</td>" +
               $"<td style='color:{color}'>{status}</td>" +
               $"<td>{HtmlEncoder.Default.Encode(x.Details)}</td></tr>";
    }));

    var html = "<!doctype html><html lang='ru'><head><meta charset='utf-8'>" +
        "<title>ВышBuild</title><style>body{font-family:Arial,sans-serif;max-width:950px;" +
        "margin:40px auto;padding:0 20px}table{width:100%;border-collapse:collapse}" +
        "th,td{border-bottom:1px solid #ddd;padding:12px;text-align:left}" +
        "th{background:#eee}</style></head><body>" +
        $"<h1>ВышBuild: {HtmlEncoder.Default.Encode(summary.Assignment)}</h1>" +
        $"<p>Всего: {summary.Total}. Успешно: {summary.Passed}. " +
        $"Не пройдено: {summary.Failed}. Ожидают: {summary.Pending}.</p>" +
        "<table><tr><th>Студент</th><th>Файл</th><th>Статус</th><th>Подробности</th></tr>" +
        rows + "</table></body></html>";

    return Results.Content(html, "text/html; charset=utf-8");
});

app.Run();

static IResult Error(string message, int code) =>
    Results.Json(new { error = message }, statusCode: code);

static async Task<(AssignmentSummary? Summary, IResult? Error)> LoadSummary(
    string assignment, IHttpClientFactory factory)
{
    List<Submission>? submissions;
    List<BuildReport>? reports;
    var query = Uri.EscapeDataString(assignment);

    try
    {
        var store = factory.CreateClient("store");
        using var response = await store.GetAsync($"/submissions?assignment={query}");
        if (!response.IsSuccessStatusCode)
            return (null, Error("Ошибка сервиса хранения", 502));
        submissions = await response.Content.ReadFromJsonAsync<List<Submission>>();
    }
    catch (HttpRequestException)
    {
        return (null, Error("Сервис хранения недоступен", 503));
    }
    catch (TaskCanceledException)
    {
        return (null, Error("Время ожидания сервиса хранения истекло", 504));
    }

    try
    {
        var analyze = factory.CreateClient("analyze");
        using var response = await analyze.GetAsync($"/reports?assignment={query}");
        if (!response.IsSuccessStatusCode)
            return (null, Error("Ошибка сервиса анализа", 502));
        reports = await response.Content.ReadFromJsonAsync<List<BuildReport>>();
    }
    catch (HttpRequestException)
    {
        return (null, Error("Сервис анализа недоступен", 503));
    }
    catch (TaskCanceledException)
    {
        return (null, Error("Время ожидания сервиса анализа истекло", 504));
    }

    var reportById = (reports ?? new()).ToDictionary(x => x.SubmissionId);
    var items = (submissions ?? new()).OrderByDescending(x => x.SubmittedAt)
        .Select(x =>
        {
            reportById.TryGetValue(x.Id, out var report);
            return new ReportRow(x.Id, x.Student, x.FileName, x.SubmittedAt,
                report?.Status ?? "pending", report?.Success,
                report?.Details ?? "Отчёт ещё не получен");
        }).ToList();

    var summary = new AssignmentSummary(assignment, items.Count,
        items.Count(x => x.Status == "passed"),
        items.Count(x => x.Status == "failed"),
        items.Count(x => x.Status == "pending"), items);
    return (summary, null);
}

record Submission(Guid Id, string Student, string Assignment, string FileName,
    long Size, DateTime SubmittedAt);
record BuildReport(Guid SubmissionId, string Student, string Assignment,
    string Status, bool Success, string Details, DateTime CheckedAt);
record ReportRow(Guid SubmissionId, string Student, string FileName,
    DateTime SubmittedAt, string Status, bool? Success, string Details);
record AssignmentSummary(string Assignment, int Total, int Passed, int Failed,
    int Pending, List<ReportRow> Reports);
