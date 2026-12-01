using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SmartNutrition.Api.Features.MealLogs;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

// Undefined preserves omission; Null explicitly clears a nullable field. Values are
// parsed after authorization, without decimal rounding or inferred time offsets.
public class LabResultInput
{
    public JsonElement TestCode { get; init; }
    public JsonElement TestName { get; init; }
    public JsonElement RawValue { get; init; }
    public JsonElement Value { get; init; }
    public JsonElement Comparator { get; init; }
    public JsonElement Unit { get; init; }
    public JsonElement RawReference { get; init; }
    public JsonElement ReferenceLow { get; init; }
    public JsonElement ReferenceHigh { get; init; }
    public JsonElement SourceFlag { get; init; }
    public JsonElement SourceDate { get; init; }
    public JsonElement SourceAt { get; init; }
    public JsonElement DateRaw { get; init; }
    public JsonElement DateKind { get; init; }
    public override string ToString() => nameof(LabResultInput);
}
public sealed class CreateManualLabReportRequest
{
    [JsonRequired] public Guid ClientId { get; init; }
    public JsonElement LabName { get; init; }
    public JsonElement CollectedAt { get; init; }
    public JsonElement CollectedDate { get; init; }
    [JsonRequired] public LabResultInput[]? Results { get; init; }
    public override string ToString() => nameof(CreateManualLabReportRequest);
}
public sealed class LabResultChange : LabResultInput
{
    [JsonRequired] public string? Operation { get; init; }
    public JsonElement ResultId { get; init; }
    public JsonElement ReviewStatus { get; init; }
    public JsonElement ReviewReason { get; init; }
}
public sealed class PatchLabReportRequest
{
    [JsonRequired] public int ExpectedVersionNumber { get; init; }
    [JsonRequired] public string? Reason { get; init; }
    public JsonElement LabName { get; init; }
    public JsonElement CollectedAt { get; init; }
    public JsonElement CollectedDate { get; init; }
    public JsonElement ResultChanges { get; init; }
    public override string ToString() => nameof(PatchLabReportRequest);
}
public sealed class VerifyLabReportRequest
{
    [JsonRequired] public int ExpectedVersionNumber { get; init; }
}
public sealed class CreateLabInsightRequest
{
    [JsonRequired] public int ExpectedVersionNumber { get; init; }
    [JsonRequired] public string? Summary { get; init; }
    public override string ToString() => nameof(CreateLabInsightRequest);
}
public sealed record LabReportVerificationResponse(Guid Id, Guid LabReportId, Guid VersionId, int VersionNumber, Guid DietitianId, DateTimeOffset CreatedAt)
{
    internal static LabReportVerificationResponse From(LabReportVerification v, LabReportVersion version) =>
        new(v.Id, version.LabReportId, version.Id, version.VersionNumber, v.DietitianId, v.CreatedAt);
}
public sealed record LabInsightResponse(Guid Id, Guid LabReportId, Guid VersionId, int VersionNumber, DateTimeOffset CreatedAt,
    string Summary, string Method, string? ModelVersion, string[] Limitations)
{
    internal static LabInsightResponse From(LabInsight i, LabReportVersion version) => new(i.Id, version.LabReportId, version.Id,
        version.VersionNumber, i.CreatedAt, i.Summary, i.Method, i.ModelVersion, JsonSerializer.Deserialize<string[]>(i.LimitationsJson, LabHttp.Json)!);
}

internal static class LabReviewContent
{
    internal static bool Present(JsonElement e) => e.ValueKind != JsonValueKind.Undefined;
    internal static string Required(string? text, int maximum)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Contains('\0') || text.EnumerateRunes().Count() > maximum) throw new ResourceOperationException(422);
        return text;
    }
    private static string? Text(JsonElement e, int maximum, bool trim = false)
    {
        if (!Present(e) || e.ValueKind == JsonValueKind.Null) return null;
        if (e.ValueKind != JsonValueKind.String) throw new ResourceOperationException(400);
        var text = e.GetString()!;
        if (trim) text = text.Trim();
        if (text.Contains('\0') || text.EnumerateRunes().Count() > maximum) throw new ResourceOperationException(422);
        return text;
    }
    private static decimal? Number(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Null) return null;
        if (e.ValueKind != JsonValueKind.Number) throw new ResourceOperationException(400);
        try
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(e.GetRawText()));
            return LabExtractionValidator.Decimal(doc.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or OverflowException or FormatException) { throw new ResourceOperationException(422); }
    }
    private static DateOnly? Day(JsonElement e)
    {
        var text = Text(e, 10);
        if (text is null) return null;
        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : throw new ResourceOperationException(422);
    }
    private static DateTimeOffset? Instant(JsonElement e)
    {
        var text = Text(e, 40);
        if (text is null) return null;
        return MealLogInstantJsonConverter.TryParse(text, out var at) ? RecordTime.Normalize(at) : throw new ResourceOperationException(422);
    }
    internal static void Metadata(LabReport report, JsonElement name, JsonElement at, JsonElement date)
    {
        if (Present(name)) report.LabName = Text(name, 200, trim: true);
        if (Present(at)) report.CollectedAt = Instant(at);
        if (Present(date)) report.CollectedDate = Day(date);
        if (report.CollectedAt != null && report.CollectedDate != null) throw new ResourceOperationException(422);
    }
    internal static bool HasInput(LabResultInput r) => new[] { r.TestCode, r.TestName, r.RawValue, r.Value, r.Comparator, r.Unit,
        r.RawReference, r.ReferenceLow, r.ReferenceHigh, r.SourceFlag, r.SourceDate, r.SourceAt, r.DateRaw, r.DateKind }.Any(Present);
    internal static void Apply(LabResult row, LabResultInput input, bool creating)
    {
        if (Present(input.TestCode)) row.TestCode = Text(input.TestCode, 200);
        if (Present(input.TestName)) row.TestName = Text(input.TestName, 200);
        if (Present(input.RawValue)) row.RawValue = Text(input.RawValue, 2000);
        if (Present(input.Value)) row.Value = Number(input.Value);
        if (Present(input.Comparator)) row.Comparator = Text(input.Comparator, 200);
        if (Present(input.Unit)) row.Unit = Text(input.Unit, 200);
        if (Present(input.RawReference)) row.RawReference = Text(input.RawReference, 2000);
        if (Present(input.ReferenceLow)) row.ReferenceLow = Number(input.ReferenceLow);
        if (Present(input.ReferenceHigh)) row.ReferenceHigh = Number(input.ReferenceHigh);
        if (Present(input.SourceFlag)) row.SourceFlag = Text(input.SourceFlag, 2000);
        if (Present(input.SourceDate)) row.SourceDate = Day(input.SourceDate);
        if (Present(input.SourceAt)) row.SourceAt = Instant(input.SourceAt);
        if (Present(input.DateRaw)) row.DateRaw = Text(input.DateRaw, 2000);
        if (Present(input.DateKind)) row.DateKind = Text(input.DateKind, 200) ?? throw new ResourceOperationException(422);
        else if (creating) throw new ResourceOperationException(400);
        if (row.SourceDate != null && row.SourceAt != null || row.DateKind is not ("collection" or "result" or "unknown") ||
            row.Comparator is not (null or "equal" or "less_than" or "less_than_or_equal" or "greater_than" or "greater_than_or_equal")) throw new ResourceOperationException(422);
        if (creating && string.IsNullOrWhiteSpace(row.TestName) && string.IsNullOrWhiteSpace(row.RawValue)) throw new ResourceOperationException(422);
        // No approved analyte/unit trust evidence is stored by this feature.
        row.Flag = "unknown";
    }
    internal static void Review(LabResult row, LabResultChange change)
    {
        if (Present(change.ReviewStatus)) row.ReviewStatus = Text(change.ReviewStatus, 200) ?? throw new ResourceOperationException(422);
        if (Present(change.ReviewReason)) row.ReviewReason = Text(change.ReviewReason, 2000);
        if (change.Operation == "exclude") row.ReviewStatus = "excluded";
        LabAnalyteUnits.Refresh(row);
        ValidateReview(row);
    }
    internal static void ValidateReview(LabResult row)
    {
        if (row.ReviewStatus is not ("pending_review" or "accepted" or "excluded")) throw new ResourceOperationException(422);
        if (row.ReviewStatus == "accepted")
        {
            Required(row.TestName, 200); Required(row.RawValue, 2000);
            if (JsonSerializer.Deserialize<string[]>(row.WarningsJson, LabHttp.Json)!.Length > 0) Required(row.ReviewReason, 2000);
        }
        if (row.ReviewStatus == "excluded") Required(row.ReviewReason, 2000);
    }
    internal static string Snapshot(LabReport report, IEnumerable<LabResult> rows) => JsonSerializer.Serialize(new LabReportSnapshot(report.LabName,
        report.CollectedAt, report.CollectedDate, rows.OrderBy(x => x.Position).ThenBy(x => x.Id).Select(LabResultResponse.From).ToArray()), LabHttp.Json);

    internal static void Patch(LabReport report, List<LabResult> rows, PatchLabReportRequest input)
    {
        Required(input.Reason, 2000);
        if (!Present(input.LabName) && !Present(input.CollectedAt) && !Present(input.CollectedDate) && !Present(input.ResultChanges)) throw new ResourceOperationException(400);
        Metadata(report, input.LabName, input.CollectedAt, input.CollectedDate);
        if (!Present(input.ResultChanges)) return;
        if (input.ResultChanges.ValueKind != JsonValueKind.Array) throw new ResourceOperationException(400);
        if (input.ResultChanges.GetArrayLength() is < 1 or > 1000) throw new ResourceOperationException(422);
        var seen = new HashSet<Guid>();
        foreach (var element in input.ResultChanges.EnumerateArray())
        {
            LabResultChange change;
            try { change = element.Deserialize<LabResultChange>(LabHttp.Json) ?? throw new JsonException(); }
            catch (JsonException) { throw new ResourceOperationException(400); }
            if (change.Operation == "add")
            {
                if (Present(change.ResultId) || Present(change.ReviewStatus) || Present(change.ReviewReason)) throw new ResourceOperationException(400);
                if (rows.Count >= 1000) throw new ResourceOperationException(422);
                var row = new LabResult { LabReportId = report.Id, Position = rows.Count, Source = "manual" };
                Apply(row, change, creating: true); rows.Add(row);
            }
            else if (change.Operation is "update" or "exclude")
            {
                if (change.ResultId.ValueKind != JsonValueKind.String || !Guid.TryParseExact(change.ResultId.GetString(), "D", out var id) || id == Guid.Empty) throw new ResourceOperationException(400);
                if (!seen.Add(id)) throw new ResourceOperationException(400);
                var row = rows.SingleOrDefault(x => x.Id == id) ?? throw new ResourceOperationException(422);
                if (change.Operation == "exclude")
                {
                    if (HasInput(change) || Present(change.ReviewStatus) || !Present(change.ReviewReason)) throw new ResourceOperationException(400);
                }
                else
                {
                    if (!HasInput(change) && !Present(change.ReviewStatus) && !Present(change.ReviewReason)) throw new ResourceOperationException(400);
                    Apply(row, change, creating: false);
                }
                Review(row, change);
            }
            else throw new ResourceOperationException(400);
        }
    }
}
