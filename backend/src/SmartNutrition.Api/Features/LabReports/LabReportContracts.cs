using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SmartNutrition.Api.Features.MealLogs;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

public sealed record LabDocumentSummary(Guid Id, string OriginalFileName, string MediaType, long SizeBytes, int? PageCount, string Status);
public sealed record LabReportSummaryResponse(Guid Id, Guid ClientId, string Source, string? LabName,
    DateTimeOffset? CollectedAt, DateOnly? CollectedDate, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    int VersionNumber, string? ProcessingStatus, string VerificationStatus, LabDocumentSummary? Document)
{
    internal static LabReportSummaryResponse From(LabReport r) => new(r.Id, r.ClientId, r.Source, r.LabName,
        r.CollectedAt, r.CollectedDate, r.CreatedAt, r.UpdatedAt, r.VersionNumber, null, "unverified",
        r.Document is { } d ? new(d.Id, d.OriginalFileName, d.MediaType, d.SizeBytes, d.PageCount, d.Status) : null);
}
public sealed record LabReportShareResponse(Guid? Id, Guid LabReportId, Guid RelationshipId, bool IsGranted, DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt)
{
    internal static LabReportShareResponse From(LabReportShare? row, Guid report, Guid relationship) =>
        new(row?.Id, report, relationship, row?.IsGranted ?? false, row?.CreatedAt, row?.UpdatedAt);
}
public sealed record ConsentRecordResponse(Guid Id, Guid RelationshipId, string ConsentType, string Scope, bool Granted,
    string PolicyVersion, DateTimeOffset RecordedAt, DateTimeOffset? WithdrawnAt)
{
    internal static ConsentRecordResponse From(ConsentRecord r) => new(r.Id, r.RelationshipId, r.ConsentType, r.Scope, r.Granted, r.PolicyVersion, r.RecordedAt, r.WithdrawnAt);
}
public sealed class UpdateLabReportShareRequest
{
    [JsonRequired] public Guid RelationshipId { get; init; }
    [JsonRequired] public bool IsGranted { get; init; }
}
public sealed class CreateConsentRecordRequest
{
    [JsonRequired] public Guid RelationshipId { get; init; }
    [JsonRequired] public string? ConsentType { get; init; }
    [JsonRequired] public string? Scope { get; init; }
    [JsonRequired] public bool Granted { get; init; }
    [JsonRequired] public string? PolicyVersion { get; init; }
    public override string ToString() => nameof(CreateConsentRecordRequest);
}

public sealed class LabReportOptions
{
    public bool SyntheticDevelopmentEnabled { get; set; }
    public string LocalStoragePath { get; set; } = "";
}

// There is no published legal policy in this repository. This fixture can only be used
// in an explicitly enabled Development host with synthetic data. Production has no policy.
public sealed class LabConsentPolicy(IWebHostEnvironment environment, Microsoft.Extensions.Options.IOptions<LabReportOptions> options)
{
    internal const string LegacySyntheticVersion = "synthetic-development-v1";
    internal const string LegacySyntheticText = "SYNTHETIC TEST FIXTURE ONLY. Relationship-scoped lab report sharing; no real person or legal consent.";
    internal const string SyntheticVersion = "synthetic-development-v2";
    internal const string SyntheticText = "SYNTHETIC TEST FIXTURE ONLY. Relationship-scoped lab report sharing and permission for this relationship's dietitian to create and review manual lab reports for the client; no real person or legal consent.";
    public bool Available => environment.IsDevelopment() && options.Value.SyntheticDevelopmentEnabled;
    internal string Version => Available ? SyntheticVersion : "";
    internal string Hash => Available ? TextHash(SyntheticText) : "";
    internal string LegacyHash => Available ? TextHash(LegacySyntheticText) : "";
    private static string TextHash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    internal void Require() { if (!Available) throw new ResourceOperationException(422); }
    internal string HashFor(string version) => Available && version == SyntheticVersion ? Hash
        : Available && version == LegacySyntheticVersion ? LegacyHash : throw new ResourceOperationException(422);
    internal void Validate(CreateConsentRecordRequest request)
    {
        Require();
        if (request.RelationshipId == Guid.Empty || request.ConsentType != "lab_report_sharing" || request.Scope != "relationship" ||
            !request.Granted || request.PolicyVersion is null) throw new ResourceOperationException(422);
        _ = HashFor(request.PolicyVersion);
    }
}

internal static class LabHttp
{
    internal const int MaxFile = 20 * 1024 * 1024;
    internal const int MaxEnvelope = MaxFile + 64 * 1024;
    internal const int MaxJson = 512 * 1024;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, PropertyNameCaseInsensitive = false };

    internal static void Query(HttpRequest request, params string[] allowed)
    {
        if (request.Query.Any(x => !allowed.Contains(x.Key, StringComparer.Ordinal) || x.Value.Count != 1)) throw new ResourceOperationException(400);
    }
    internal static void NoBody(HttpRequest request)
    {
        if (request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true || request.ContentLength > 0)
            throw new ResourceOperationException(400);
    }
    internal static (int Page, int Size) Page(HttpRequest request)
    {
        if (!int.TryParse(request.Query["page"], NumberStyles.None, CultureInfo.InvariantCulture, out var page) ||
            !int.TryParse(request.Query["pageSize"], NumberStyles.None, CultureInfo.InvariantCulture, out var size) ||
            page < 1 || size is < 1 or > 100 || (long)(page - 1) * size > int.MaxValue) throw new ResourceOperationException(400);
        return (page, size);
    }
    internal static Guid Relationship(HttpRequest request)
    {
        if (!Guid.TryParseExact(request.Query["relationshipId"], "D", out var id) || id == Guid.Empty) throw new ResourceOperationException(400);
        return id;
    }
    internal static async Task<byte[]> Bytes(Stream input, int maximum, CancellationToken token)
    {
        using var output = new MemoryStream(); var buffer = new byte[16384]; int read;
        while ((read = await input.ReadAsync(buffer, token)) != 0)
        {
            if (output.Length + read > maximum) throw new ResourceOperationException(413);
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
    internal static async Task<T> Body<T>(HttpRequest request, CancellationToken token, int maximum = 4096) where T : class
    {
        if (!request.HasJsonContentType()) throw new ResourceOperationException(415);
        var bytes = await Bytes(request.Body, maximum, token);
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
            UniqueProperties(doc.RootElement);
            return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new JsonException();
        }
        catch (JsonException) { throw new ResourceOperationException(400); }
    }
    private static void UniqueProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            { if (!names.Add(property.Name)) throw new JsonException(); UniqueProperties(property.Value); }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) UniqueProperties(item);
    }
    internal static (string? Name, DateTimeOffset? At, DateOnly? Date) Metadata(IReadOnlyDictionary<string, string> fields)
    {
        fields.TryGetValue("labName", out var name); name = name?.Trim();
        if (name is not null && (name.Contains('\0') || name.EnumerateRunes().Count() > 200)) throw new ResourceOperationException(422);
        DateTimeOffset? at = null; DateOnly? date = null;
        if (fields.TryGetValue("collectedAt", out var instant))
        {
            if (!MealLogInstantJsonConverter.TryParse(instant, out var value)) throw new ResourceOperationException(422);
            at = RecordTime.Normalize(value);
        }
        if (fields.TryGetValue("collectedDate", out var day))
        {
            if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)) throw new ResourceOperationException(422);
            date = value;
        }
        if (at is not null && date is not null) throw new ResourceOperationException(422);
        return (name, at, date);
    }
}
