using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmartNutrition.Api.Features.LabReports;

public sealed class LabGeminiOptions
{
    public bool Enabled { get; set; }
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "gemini-3.5-flash-lite";
    public int MaximumFileBytes { get; set; } = 10 * 1024 * 1024;
    public int MaximumPages { get; set; } = 5;
    public int MaximumOutputTokens { get; set; } = 16384;
    public int TimeoutSeconds { get; set; } = 90;
    public int MaximumRetries { get; set; } = 1;
    public int RetryDelayMilliseconds { get; set; } = 1000;
    public int UserJobsPerDay { get; set; } = 10;
    public int ApplicationJobsPerDay { get; set; } = 100;
    internal const int MaximumResponseBytes = 1024 * 1024;

    // These are separate from FoodAnalyses. There is deliberately no real-data switch.
    internal bool Valid() => !Enabled ||
        !string.IsNullOrWhiteSpace(ApiKey) && ApiKey.Length <= 512 && !ApiKey.Any(char.IsControl) &&
        Regex.IsMatch(Model, "^gemini-[a-z0-9][a-z0-9.-]{0,79}$", RegexOptions.CultureInvariant) &&
        MaximumFileBytes is >= 1 and <= LabHttp.MaxFile && MaximumPages is >= 1 and <= 20 &&
        MaximumOutputTokens is >= 1024 and <= 32768 && TimeoutSeconds is >= 1 and <= 120 &&
        MaximumRetries is >= 0 and <= 1 && RetryDelayMilliseconds is >= 1 and <= 5000 &&
        UserJobsPerDay is >= 1 and <= 100 && ApplicationJobsPerDay is >= 1 and <= 1000;
}

// An operator cannot label an arbitrary upload "synthetic" through configuration,
// filename, client metadata or document text. Only the exact reviewed fixture bytes
// compiled into this manifest are allowed, and only on a Development host.
public sealed class LabSyntheticDocumentPolicy(IWebHostEnvironment environment)
{
    private sealed record Fixture(string Id, string Sha256, string MediaType, int Pages, long SizeBytes);
    private static readonly Fixture[] Fixtures = Load();
    internal bool Allows(LabReportDocument document) => environment.IsDevelopment() && document.Status == "clean" && document.DeletedAt == null &&
        Fixtures.Any(x => string.Equals(x.Sha256, document.Sha256, StringComparison.OrdinalIgnoreCase) && x.MediaType == document.MediaType &&
            x.Pages == (document.PageCount ?? 1) && x.SizeBytes == document.SizeBytes);

    // Reviewed synthetic fixtures keep their exact bytes in Development, so the hash match above
    // still works after uploads are re-encoded. Any other upload is stored re-encoded.
    internal bool IsFixture(byte[] bytes, string? mediaType)
    {
        if (!environment.IsDevelopment()) return false;
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        return Fixtures.Any(x => x.MediaType == mediaType && x.SizeBytes == bytes.LongLength && string.Equals(x.Sha256, hash, StringComparison.OrdinalIgnoreCase));
    }

    internal void RequireBytes(byte[] bytes, LabReportDocument document)
    {
        if (!Allows(document) || bytes.LongLength != document.SizeBytes ||
            !Convert.ToHexString(SHA256.HashData(bytes)).Equals(document.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new LabExtractionException("invalid_document");
    }

    private static Fixture[] Load()
    {
        using var stream = typeof(LabSyntheticDocumentPolicy).Assembly.GetManifestResourceStream("SmartNutrition.LabSyntheticDocuments.json")!;
        return JsonSerializer.Deserialize<Fixture[]>(stream, LabHttp.Json) ?? throw new InvalidOperationException("Synthetic fixture manifest is missing.");
    }
}

// A single route keeps all existing U11 authorization/scan/version/cancellation logic.
public sealed class LabExtractionRouter(LabExtractionClient local, GeminiLabExtractionClient gemini,
    Microsoft.Extensions.Options.IOptions<LabGeminiOptions> options, LabConsentPolicy policy) : ILabExtractionClient
{
    public Task<LabExtraction> ExtractAsync(byte[] bytes, LabReportDocument document, CancellationToken token) =>
        policy.IsSynthetic && options.Value.Enabled ? gemini.ExtractAsync(bytes, document, token) : local.ExtractAsync(bytes, document, token);
}
