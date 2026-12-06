using System.IO.Compression;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var dataPath = Environment.GetEnvironmentVariable("DATA_DIR") ?? "data";
builder.Services.AddSingleton(new ReportStorage(dataPath));
var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/reports", async (HttpRequest request, ReportStorage storage) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest(new { error = "Ожидается multipart/form-data" });

    var form = await request.ReadFormAsync();
    var file = form.Files.GetFile("file");
    var student = form["student"].ToString();
    var assignment = form["assignment"].ToString();
    var idText = form["submissionId"].ToString();

    if (!Guid.TryParse(idText, out var id) || file is null ||
        string.IsNullOrWhiteSpace(student) || string.IsNullOrWhiteSpace(assignment))
        return Results.BadRequest(new { error = "Нужны submissionId, student, assignment и file" });

    if (file.Length > 10 * 1024 * 1024)
        return Results.BadRequest(new { error = "Файл должен быть не больше 10 МБ" });

    var (success, details) = await CheckFile(file);
    var report = new BuildReport(id, student, assignment,
        success ? "passed" : "failed", success, details, DateTime.UtcNow);

    storage.Save(report);
    return Results.Ok(report);
});

app.MapGet("/reports", (string? assignment, ReportStorage storage) =>
    Results.Ok(storage.GetAll(assignment)));

app.MapGet("/reports/{id:guid}", (Guid id, ReportStorage storage) =>
{
    var report = storage.GetById(id);
    return report is null ? Results.NotFound(new { error = "Отчёт не найден" }) : Results.Ok(report);
});

app.Run();

static async Task<(bool Success, string Details)> CheckFile(IFormFile file)
{
    if (file.Length == 0)
        return (false, "Файл пустой");

    var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
    if (extension == ".zip")
    {
        try
        {
            using var memory = new MemoryStream();
            await file.CopyToAsync(memory);
            memory.Position = 0;
            using var zip = new ZipArchive(memory, ZipArchiveMode.Read);
            var names = zip.Entries.Where(x => x.Length > 0)
                .Select(x => x.FullName.ToLowerInvariant()).ToList();

            var csharp = names.Any(x => x.EndsWith(".csproj")) &&
                         names.Any(x => x.EndsWith(".cs"));
            var python = names.Any(x => x.EndsWith(".py"));
            var javascript = names.Any(x => x.EndsWith("package.json")) &&
                             names.Any(x => x.EndsWith(".js"));
            var cpp = names.Any(x => x.EndsWith("cmakelists.txt")) &&
                      names.Any(x => x.EndsWith(".cpp"));
            var go = names.Any(x => x.EndsWith("go.mod")) &&
                     names.Any(x => x.EndsWith(".go"));

            var success = csharp || python || javascript || cpp || go;
            return (success, success
                ? "В архиве найдены исходники и признаки проекта"
                : "В архиве не найдена подходящая структура проекта");
        }
        catch (InvalidDataException)
        {
            return (false, "ZIP-архив повреждён");
        }
    }

    if (extension is ".cs" or ".py" or ".cpp" or ".go" or ".js")
    {
        using var reader = new StreamReader(file.OpenReadStream());
        var source = await reader.ReadToEndAsync();
        var success = !string.IsNullOrWhiteSpace(source) && (extension switch
        {
            ".cs" => source.Contains("Main(") || source.Contains("Console.WriteLine("),
            ".py" => source.Contains("print(") || source.Contains("def "),
            ".cpp" => source.Contains("main("),
            ".go" => source.Contains("func main("),
            ".js" => source.Contains("console.log(") || source.Contains("function "),
            _ => false
        });
        return (success, success
            ? "Найден исходный код с типовой конструкцией языка"
            : "Не удалось найти ожидаемые конструкции исходного кода");
    }

    return (false, "Поддерживаются ZIP и файлы .cs, .py, .cpp, .go, .js");
}

record BuildReport(Guid SubmissionId, string Student, string Assignment,
    string Status, bool Success, string Details, DateTime CheckedAt);

class ReportStorage
{
    private readonly string _filePath;
    private readonly List<BuildReport> _reports;
    private readonly object _sync = new();

    public ReportStorage(string folder)
    {
        Directory.CreateDirectory(folder);
        _filePath = Path.Combine(folder, "reports.json");
        _reports = File.Exists(_filePath)
            ? JsonSerializer.Deserialize<List<BuildReport>>(File.ReadAllText(_filePath)) ?? new()
            : new();
    }

    public void Save(BuildReport report)
    {
        lock (_sync)
        {
            _reports.RemoveAll(x => x.SubmissionId == report.SubmissionId);
            _reports.Add(report);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(_reports));
        }
    }

    public List<BuildReport> GetAll(string? assignment)
    {
        lock (_sync)
            return _reports.Where(x => assignment is null ||
                x.Assignment.Equals(assignment, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public BuildReport? GetById(Guid id)
    {
        lock (_sync)
            return _reports.FirstOrDefault(x => x.SubmissionId == id);
    }
}
