using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var dataPath = Environment.GetEnvironmentVariable("DATA_DIR") ?? "data";
builder.Services.AddSingleton(new SubmissionStorage(dataPath));
var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/artifacts", async (HttpRequest request, SubmissionStorage storage) =>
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

    var submission = await storage.SaveAsync(student, assignment, file);
    return Results.Created($"/submissions/{submission.Id}", submission);
});

app.MapGet("/submissions", (string? assignment, SubmissionStorage storage) =>
    Results.Ok(storage.GetAll(assignment)));

app.MapGet("/submissions/{id:guid}", (Guid id, SubmissionStorage storage) =>
{
    var submission = storage.GetById(id);
    return submission is null ? Results.NotFound() : Results.Ok(submission);
});

app.MapGet("/artifacts/{id:guid}", (Guid id, SubmissionStorage storage) =>
{
    var submission = storage.GetById(id);
    if (submission is null)
        return Results.NotFound(new { error = "Файл не найден" });

    return Results.File(storage.GetFilePath(id), "application/octet-stream", submission.FileName);
});

app.Run();

record Submission(Guid Id, string Student, string Assignment, string FileName,
    long Size, DateTime SubmittedAt);

class SubmissionStorage
{
    private readonly string _folder;
    private readonly string _jsonPath;
    private readonly List<Submission> _submissions;
    private readonly object _sync = new();

    public SubmissionStorage(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(Path.Combine(folder, "files"));
        _jsonPath = Path.Combine(folder, "submissions.json");
        _submissions = File.Exists(_jsonPath)
            ? JsonSerializer.Deserialize<List<Submission>>(File.ReadAllText(_jsonPath)) ?? new()
            : new();
    }

    public async Task<Submission> SaveAsync(string student, string assignment, IFormFile file)
    {
        var id = Guid.NewGuid();
        var path = GetFilePath(id);
        await using (var output = File.Create(path))
            await file.CopyToAsync(output);

        var fileName = Path.GetFileName(file.FileName.Replace('\\', '/'));
        var submission = new Submission(id, student, assignment, fileName,
            new FileInfo(path).Length, DateTime.UtcNow);

        lock (_sync)
        {
            _submissions.Add(submission);
            File.WriteAllText(_jsonPath, JsonSerializer.Serialize(_submissions));
        }

        return submission;
    }

    public List<Submission> GetAll(string? assignment)
    {
        lock (_sync)
            return _submissions.Where(x => assignment is null ||
                x.Assignment.Equals(assignment, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public Submission? GetById(Guid id)
    {
        lock (_sync)
            return _submissions.FirstOrDefault(x => x.Id == id);
    }

    public string GetFilePath(Guid id) => Path.Combine(_folder, "files", id.ToString("N"));
}
