using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartNutrition.Api.Features.LabReports;

// Explicit opt-in runner. Uses the production client/gate/parser, never the
// application DB or app host. No arbitrary upload path can bypass the fixture gate.
if (args.Length == 2 && args[0] == "fixtures") return LayoutFixtures.Generate(Path.GetFullPath(args[1]));
if (args.Length == 2 && args[0] == "audit-text") return GoldTextAudit.Run(Path.GetFullPath(args[1]));
// reparse: re-runs the CURRENT server parser over model rows already stored by an
// earlier live run (no provider call). It measures parser/warning changes only.
if (!(args.Length == 3 && args[0] is "live" or "replay" || args.Length == 4 && args[0] == "reparse"))
{ Console.WriteLine("Usage: LabGeminiValidation live|replay REPOSITORY_ROOT NEW_OUTPUT_DIRECTORY | reparse REPOSITORY_ROOT NEW_OUTPUT_DIRECTORY EARLIER_LIVE_RUN | fixtures REPOSITORY_ROOT"); return 2; }
var mode = args[0]; var root = Path.GetFullPath(args[1]); var destination = Path.GetFullPath(args[2]);
var earlier = mode == "reparse" ? Path.GetFullPath(args[3]) : null;
var promptSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LabGeminiOutput.Prompt))).ToLowerInvariant();
var schemaSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LabGeminiOutput.Schema.GetRawText()))).ToLowerInvariant();
if (Directory.Exists(destination)) { Console.WriteLine("Choose a new output directory; previous runs are immutable."); return 2; }
var configuration = new ConfigurationBuilder().AddUserSecrets(typeof(GeminiLabExtractionClient).Assembly, optional: true).AddEnvironmentVariables().Build();
var apiKey = configuration["LabReports:Gemini:ApiKey"] ?? configuration["GEMINI_API_KEY"];
if (mode == "live" && string.IsNullOrWhiteSpace(apiKey)) { Console.WriteLine("Live run unavailable: configure LabReports:Gemini:ApiKey or process GEMINI_API_KEY locally."); return 3; }
var settings = new LabGeminiOptions { Enabled = true, ApiKey = mode == "live" ? apiKey! : "synthetic-replay-no-key" };
// Same defaults as appsettings.json: model, file/page limits, timeout and one retry.
// Model/output policy match application defaults; no case-specific tuning/retries.
if (configuration["LabReports:Gemini:Model"] is { } model) settings.Model = model;
var old = Path.Combine(root, "output", "u13-gemini-comparison", "diverse");
var fresh = Path.Combine(root, "tools", "lab-gemini-validation", "fixtures");
var layouts = Path.Combine(fresh, "layouts");
var cases = new List<(string Stage, string Id, string Path, int Pages, string Hash, JsonElement? Recorded, string MediaType)>();
using (var manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(old, "manifest.json"))))
    foreach (var entry in manifest.RootElement.GetProperty("cases").EnumerateArray())
    {
        var id = entry.GetProperty("id").GetString()!; JsonElement? recorded = null;
        if (mode == "replay")
        {
            using var recording = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(old, "gemini", id + ".json")));
            recorded = recording.RootElement.GetProperty("response").Clone();
            if (recording.RootElement.GetProperty("inputSha256").GetString() != entry.GetProperty("sha256").GetString()) throw new InvalidOperationException("Recorded input hash mismatch.");
        }
        cases.Add(("fixed146", id, Path.Combine(old, "inputs", id + ".pdf"), entry.GetProperty("pages").GetInt32(), entry.GetProperty("sha256").GetString()!, recorded, "application/pdf"));
    }
if (mode is "live" or "reparse")
{
    using (var manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(fresh, "manifest.json"))))
        foreach (var entry in manifest.RootElement.GetProperty("cases").EnumerateArray())
            cases.Add(("unseen", entry.GetProperty("id").GetString()!, Path.Combine(fresh, entry.GetProperty("file").GetString()!), entry.GetProperty("pages").GetInt32(), entry.GetProperty("sha256").GetString()!, null, "application/pdf"));
    // Development and held-out layout cases are separate stages; holdout is never used for tuning.
    using (var manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(layouts, "manifest.json"))))
        foreach (var entry in manifest.RootElement.GetProperty("cases").EnumerateArray())
            cases.Add(("layout-" + entry.GetProperty("stage").GetString(), entry.GetProperty("id").GetString()!, Path.Combine(layouts, entry.GetProperty("file").GetString()!),
                entry.GetProperty("pages").GetInt32(), entry.GetProperty("sha256").GetString()!, null, entry.GetProperty("mediaType").GetString()!));
}
var previous = new Dictionary<string, string>();
if (earlier is not null)
    using (var run = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(earlier, "run.json"))))
        foreach (var entry in run.RootElement.GetProperty("cases").EnumerateArray())
            if (entry.GetProperty("status").GetString() == "ok") previous[entry.GetProperty("Id").GetString()!] = entry.GetProperty("inputSha256").GetString()!;
if (earlier is not null) cases.RemoveAll(x => !previous.TryGetValue(x.Id, out var hash) || hash != x.Hash);
Directory.CreateDirectory(destination);
var started = DateTimeOffset.UtcNow;
var reports = new List<object>();
var failures = 0;
var proofs = new Dictionary<string, string>();
foreach (var path in new[] { Path.Combine(old, "manifest.json"), Path.Combine(old, "gold.json"), Path.Combine(fresh, "manifest.json"), Path.Combine(fresh, "gold.json"),
    Path.Combine(layouts, "manifest.json"), Path.Combine(layouts, "gold.json") })
    proofs[Path.GetRelativePath(root, path)] = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path))).ToLowerInvariant();
foreach (var entry in cases)
{
    var bytes = await File.ReadAllBytesAsync(entry.Path);
    if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(entry.Hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Frozen document mismatch.");
    var document = new LabReportDocument { Id = Guid.NewGuid(), LabReportId = Guid.NewGuid(), Status = "clean",
        SizeBytes = bytes.Length, PageCount = entry.MediaType == "application/pdf" ? entry.Pages : null, Sha256 = entry.Hash, MediaType = entry.MediaType };
    if (earlier is not null)
    {
        var timerReparse = Stopwatch.StartNew();
        using var stored = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(earlier, entry.Id + ".json")));
        var rows = new JsonArray(stored.RootElement.GetProperty("results").EnumerateArray().OrderBy(r => r.GetProperty("position").GetInt32())
            .Select(r => JsonNode.Parse(r.GetProperty("rawCells")[0].GetProperty("cells").GetRawText())).ToArray());
        var reparsed = LabGeminiOutput.Parse(new JsonObject { ["rows"] = rows }.ToJsonString(), document, stored.RootElement.GetProperty("modelVersion").GetString()!,
            LabGeminiOutput.PdfPageText(bytes, document));
        var node = JsonNode.Parse(reparsed.Json)!;
        node["metrics"] = new JsonObject { ["inputTokens"] = null, ["outputTokens"] = null, ["thinkingTokens"] = null, ["httpAttempts"] = 0, ["elapsedMilliseconds"] = 0 };
        await File.WriteAllTextAsync(Path.Combine(destination, entry.Id + ".json"), node.ToJsonString(), new UTF8Encoding(false));
        reports.Add(new { entry.Stage, entry.Id, status = "ok", rows = reparsed.Results.Count, seconds = timerReparse.Elapsed.TotalSeconds, inputSha256 = entry.Hash });
        continue;
    }
    using var handler = mode == "live" ? (HttpMessageHandler)new SyntheticDiagnosticHandler() : new Replay(entry.Recorded!.Value);
    using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    var provider = new GeminiLabExtractionClient(http, Options.Create(settings), new LabSyntheticDocumentPolicy(new SyntheticEnvironment()), NullLogger<GeminiLabExtractionClient>.Instance);
    var timer = Stopwatch.StartNew();
    try
    {
        var extraction = await provider.ExtractAsync(bytes, document, default);
        await File.WriteAllTextAsync(Path.Combine(destination, entry.Id + ".json"), extraction.Json, new UTF8Encoding(false));
        reports.Add(new { entry.Stage, entry.Id, status = "ok", rows = extraction.Results.Count, seconds = timer.Elapsed.TotalSeconds, inputSha256 = entry.Hash });
        Console.WriteLine($"{mode}: {entry.Id}: {extraction.Results.Count} rows, {timer.Elapsed.TotalSeconds:F2}s");
    }
    catch (LabExtractionException error)
    {
        failures++;
        reports.Add(new { entry.Stage, entry.Id, status = "failed", errorCode = error.Code, diagnosticCode = error.DiagnosticCode, seconds = timer.Elapsed.TotalSeconds, inputSha256 = entry.Hash });
        Console.WriteLine($"{mode}: {entry.Id}: {error.Code} ({error.DiagnosticCode ?? "invalid_output"})");
        if (handler is SyntheticDiagnosticHandler diagnostic) Console.WriteLine("Synthetic request diagnostic: " + diagnostic.SafeReason);
        // A uniform infrastructure/credential error is not a document accuracy
        // result. Do not repeat it over the remaining fixtures.
        if (mode == "live" && error.Code == "ocr_unavailable") break;
    }
}
foreach (var (path, hash) in proofs)
    if (Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(root, path)))).ToLowerInvariant() != hash) throw new InvalidOperationException("Frozen evidence changed.");
await File.WriteAllTextAsync(Path.Combine(destination, "run.json"), JsonSerializer.Serialize(new { mode, model = settings.Model, syntheticOnly = true, sourceRun = earlier is null ? null : Path.GetRelativePath(root, earlier),
    promptVersion = LabGeminiOutput.Version, startedUtc = started, finishedUtc = DateTimeOffset.UtcNow,
    realProviderCalls = mode == "live", noDatabase = true, promptSha256, schemaSha256, fixtureProofs = proofs, cases = reports,
    replayLimit = mode == "replay" ? "Old responses had four raw fields only; additional fields are null/unknown and location is page 1, unscored. No new provider accuracy measurement." : null }, new JsonSerializerOptions { WriteIndented = true }));
return failures == 0 ? 0 : 1;

sealed class Replay(JsonElement recording) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var envelope = JsonNode.Parse(recording.GetRawText())!;
        var part = envelope["candidates"]![0]!["content"]!["parts"]![0]!;
        var output = JsonNode.Parse(part["text"]!.GetValue<string>())!;
        foreach (var row in output["rows"]!.AsArray())
        { row!["sourceFlag"] = null; row["dateRaw"] = null; row["dateKind"] = "unknown"; row["pageNumber"] = 1; }
        part["text"] = output.ToJsonString();
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(envelope.ToJsonString(), Encoding.UTF8, "application/json") });
    }
}
sealed class SyntheticEnvironment : IWebHostEnvironment
{
    public string EnvironmentName { get; set; } = "Development"; public string ApplicationName { get; set; } = "Synthetic lab validation";
    public string ContentRootPath { get; set; } = ""; public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    public string WebRootPath { get; set; } = ""; public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
}

// Diagnostics are restricted to this known-synthetic harness. The application
// never reads provider errors. Never emit a provider message or arbitrary string.
sealed class SyntheticDiagnosticHandler() : DelegatingHandler(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
{
    internal string SafeReason { get; private set; } = "unclassified";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var response = await base.SendAsync(request, token);
        if (!response.IsSuccessStatusCode && response.Content.Headers.ContentLength is null or <= 65536)
        {
            await response.Content.LoadIntoBufferAsync(65536, token);
            var body = await response.Content.ReadAsStringAsync(token);
            foreach (var (needle, code) in new[] { ("too many states", "schema_complexity"), ("too complex", "schema_complexity"),
                ("maxLength", "schema_max_length"), ("additionalProperties", "schema_additional_properties"),
                ("response_json_schema", "schema_rejected"), ("responseJsonSchema", "schema_rejected"),
                ("API key not valid", "invalid_key"), ("not found", "model_not_found"), ("quota", "quota"),
                ("thinking", "thinking_configuration"), ("max_output_tokens", "output_token_configuration"),
                ("malformed", "malformed_http_request"), ("INVALID_ARGUMENT", "invalid_argument"), ("UNAUTHENTICATED", "unauthenticated") })
                if (body.Contains(needle, StringComparison.OrdinalIgnoreCase)) { SafeReason = code; break; }
        }
        return response;
    }
}
