using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;

namespace SmartNutrition.Api.Features.LabReports;

public sealed record LabResultHistoryItem(Guid LabReportId, string? LabName, Guid VersionId, int VersionNumber,
    DateTimeOffset VerifiedAt, Guid ResultId, string TestCode, string TestName, string Unit, string? RawValue,
    decimal? Value, string? Comparator, string? RawReference, decimal? ReferenceLow, decimal? ReferenceHigh,
    string Flag, string? SourceFlag, DateOnly? Date, DateTimeOffset? DateAt, string DateKind, string? DateRaw,
    string DateSource, string[] Warnings);

public sealed record LabResultHistoryResponse(IReadOnlyList<LabResultHistoryItem> Items, int Page, int PageSize,
    int TotalCount, string ConsistencyToken, string AnalyteSource);

internal static class LabResultHistory
{
    // Exact manifest identity only: the unit must be one the entry lists. No conversion, no name matching.
    internal static LabAnalyteUnits.Entry Analyte(string? testCode, string? unit) =>
        LabAnalyteUnits.Entries.SingleOrDefault(x => x.Code == testCode && x.Units.Contains(unit, StringComparer.Ordinal))
            ?? throw new Relationships.ResourceOperationException(400);

    // The caller holds a REPEATABLE READ transaction and has authorized the relationship.
    internal static async Task<LabResultHistoryResponse> Read(AppDbContext database, Guid clientId, Guid relationshipId,
        LabAnalyteUnits.Entry analyte, string unit, (int Page, int Size) page, string? expectedToken, CancellationToken token)
    {
        // Only accepted rows of a report's current, verified content version under a report-level grant.
        // shortcut: one analyte of one client is read whole and ordered in memory; move ordering to SQL if series exceed a few thousand rows.
        var rows = await (
            from result in database.LabResults.AsNoTracking()
            join report in database.LabReports.AsNoTracking() on result.LabReportId equals report.Id
            join version in database.LabReportVersions.AsNoTracking()
                on new { ReportId = report.Id, report.VersionNumber } equals new { ReportId = version.LabReportId, version.VersionNumber }
            let verifiedAt = database.LabReportVerifications.Where(v => v.LabReportVersionId == version.Id).Select(v => (DateTimeOffset?)v.CreatedAt).Min()
            where report.ClientId == clientId && report.DeletedAt == null &&
                !database.LabReportShares.Any(s => s.LabReportId == report.Id && s.RelationshipId == relationshipId && !s.IsGranted) &&
                !database.LabReportDocuments.Any(d => d.LabReportId == report.Id && d.Status != "clean") &&
                verifiedAt != null && result.ReviewStatus == "accepted" &&
                result.TestCode == analyte.Code && result.TestName == analyte.Name && result.Unit == unit
            select new { Result = result, report.LabName, report.CollectedAt, report.CollectedDate, VersionId = version.Id, version.VersionNumber, VerifiedAt = verifiedAt!.Value })
            .ToListAsync(token);

        var items = rows.Select(x =>
        {
            var r = x.Result;
            var fromResult = r.SourceAt is not null || r.SourceDate is not null;
            var fromReport = !fromResult && (x.CollectedAt is not null || x.CollectedDate is not null);
            var item = new LabResultHistoryItem(r.LabReportId, x.LabName, x.VersionId, x.VersionNumber, x.VerifiedAt, r.Id,
                r.TestCode!, r.TestName!, r.Unit!, r.RawValue, r.Value, r.Comparator, r.RawReference, r.ReferenceLow, r.ReferenceHigh,
                r.Flag, r.SourceFlag,
                fromResult ? r.SourceDate : fromReport ? x.CollectedDate : null,
                fromResult ? r.SourceAt : fromReport ? x.CollectedAt : null,
                fromReport ? "collection" : r.DateKind, r.DateRaw,
                fromResult ? "result" : fromReport ? "report" : "none",
                JsonSerializer.Deserialize<string[]>(r.WarningsJson, LabHttp.Json)!);
            return (Item: item, r.Position);
        }).ToList();

        // Known dates first (calendar day, then instant; date-only rows carry no invented time), unknown last;
        // repeated same-day rows all stay, ordered by source report and row position.
        var ordered = items
            .OrderBy(x => x.Item.DateSource == "none" ? 1 : 0)
            .ThenBy(x => x.Item.Date ?? (x.Item.DateAt is { } at ? DateOnly.FromDateTime(at.UtcDateTime) : DateOnly.MaxValue))
            .ThenBy(x => x.Item.DateAt is null ? 0 : 1).ThenBy(x => x.Item.DateAt)
            .ThenBy(x => x.Item.LabReportId).ThenBy(x => x.Position).ThenBy(x => x.Item.ResultId)
            .Select(x => x.Item).ToList();

        var current = Token(ordered);
        if (expectedToken is not null && expectedToken != current) throw new Relationships.ResourceOperationException(409);
        return new(ordered.Skip((page.Page - 1) * page.Size).Take(page.Size).ToArray(), page.Page, page.Size, ordered.Count,
            current, LabAnalyteUnits.Version);
    }

    // Identifies the exact report content versions in the series; any correction, (un)verification,
    // share/consent change or deletion that alters the series changes it.
    private static string Token(IEnumerable<LabResultHistoryItem> items)
    {
        var text = string.Join('\n', items.Select(x => $"{x.LabReportId:N}:{x.VersionNumber}").Distinct().Order(StringComparer.Ordinal));
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 16).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
