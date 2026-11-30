using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;

namespace SmartNutrition.Api.Features.LabReports;

public sealed class StartLabAnalysisRequest
{
    [JsonRequired] public int ExpectedVersionNumber { get; init; }
}

public sealed record LabSourceAnchor(int PageNumber, decimal[] Bbox);
public sealed record LabResultResponse(Guid Id, Guid LabReportId, string? TestCode, string? TestName,
    string? RawValue, decimal? Value, string? Comparator, string? RawUnit, string? Unit, string? RawReference,
    decimal? ReferenceLow, decimal? ReferenceHigh, string? SourceFlag, string Flag, DateOnly? SourceDate,
    DateTimeOffset? SourceAt, string? DateRaw, string DateKind, string Source, string ReviewStatus,
    string? ReviewReason, string[] Warnings, LabSourceAnchor[] SourceAnchors)
{
    internal static LabResultResponse From(LabResult r) => new(r.Id, r.LabReportId, r.TestCode, r.TestName,
        r.RawValue, r.Value, r.Comparator, r.RawUnit, r.Unit, r.RawReference, r.ReferenceLow, r.ReferenceHigh,
        r.SourceFlag, r.Flag, r.SourceDate, r.SourceAt, r.DateRaw, r.DateKind, r.Source, r.ReviewStatus,
        r.ReviewReason, JsonSerializer.Deserialize<string[]>(r.WarningsJson, LabHttp.Json)!,
        JsonSerializer.Deserialize<LabSourceAnchor[]>(r.SourceAnchorsJson, LabHttp.Json)!);
}
public sealed record LabProcessingResponse(Guid Id, Guid LabReportId, string Status, DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, string? ErrorCode)
{
    internal static LabProcessingResponse From(LabProcessingJob j) => new(j.Id, j.LabReportId, j.Status, j.CreatedAt, j.StartedAt, j.CompletedAt, j.ErrorCode);
}
public sealed record LabReportSnapshot(string? LabName, DateTimeOffset? CollectedAt, DateOnly? CollectedDate, LabResultResponse[] Results);
public sealed record LabReportVersionInfo(Guid Id, Guid LabReportId, int VersionNumber, DateTimeOffset CreatedAt)
{
    internal static LabReportVersionInfo From(LabReportVersion v) => new(v.Id, v.LabReportId, v.VersionNumber, v.CreatedAt);
}
public sealed record LabReportVersionResponse(Guid Id, Guid LabReportId, int VersionNumber, DateTimeOffset CreatedAt,
    string Reason, LabReportSnapshot Snapshot)
{
    internal static LabReportVersionResponse From(LabReportVersion v) => new(v.Id, v.LabReportId, v.VersionNumber,
        v.CreatedAt, v.Reason, JsonSerializer.Deserialize<LabReportSnapshot>(v.SnapshotJson, LabHttp.Json)!);
}

internal static class LabReportMetadata
{
    internal static async Task<LabReportSummaryResponse[]> Read(AppDbContext database, IReadOnlyList<LabReport> reports, CancellationToken token)
    {
        var ids = reports.Select(x => x.Id).ToArray();
        var states = await database.LabReports.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(r => new
        {
            r.Id,
            Processing = database.LabProcessingJobs.Where(j => j.LabReportId == r.Id).OrderByDescending(j => j.CreatedAt).ThenBy(j => j.Id).Select(j => j.Status).FirstOrDefault(),
            Current = database.LabReportVersions.Any(v => v.LabReportId == r.Id && v.VersionNumber == r.VersionNumber && database.LabReportVerifications.Any(p => p.LabReportVersionId == v.Id)),
            Any = database.LabReportVersions.Any(v => v.LabReportId == r.Id && database.LabReportVerifications.Any(p => p.LabReportVersionId == v.Id))
        }).ToDictionaryAsync(x => x.Id, token);
        return reports.Select(r => LabReportSummaryResponse.From(r) with
        {
            ProcessingStatus = states[r.Id].Processing,
            VerificationStatus = states[r.Id].Current ? "verified" : states[r.Id].Any ? "stale" : "unverified"
        }).ToArray();
    }
}
