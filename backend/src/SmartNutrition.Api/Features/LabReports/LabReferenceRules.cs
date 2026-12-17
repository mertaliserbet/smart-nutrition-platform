using System.Text.Json;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

public sealed record LabReferenceComparison(Guid ResultId, string Flag, string[] Warnings);

public sealed class LabReferenceRules
{
    // The caller supplies evidence from the versioned exact-match list.
    // Nonempty text alone is never a verified match. No unit conversion here.
    public LabReferenceComparison Compare(LabResult row, bool hasVerifiedAnalyteAndUnit)
    {
        var flag = "unknown";
        if (hasVerifiedAnalyteAndUnit && row.ReviewStatus == "accepted" && row.Comparator == "equal" &&
            !string.IsNullOrWhiteSpace(row.TestName) && !string.IsNullOrWhiteSpace(row.Unit) && row.Value is { } value)
        {
            if (row.ReferenceLow is { } low && row.ReferenceHigh is { } high && low <= high)
                flag = value < low ? "low" : value > high ? "high" : "normal";
            // One-sided only when the document's own text is one-sided ("<200", ">40"): a lost bound stays unknown.
            // The bound is inclusive, like the two-sided rule; no clinical target is chosen here.
            else if (row.ReferenceLow is null && row.ReferenceHigh is { } upper && OneSided(row.RawReference, '<', '≤'))
                flag = value > upper ? "high" : "normal";
            else if (row.ReferenceHigh is null && row.ReferenceLow is { } lower && OneSided(row.RawReference, '>', '≥'))
                flag = value < lower ? "low" : "normal";
        }
        var warnings = JsonSerializer.Deserialize<string[]>(row.WarningsJson, LabHttp.Json)!;
        var source = row.SourceFlag?.Trim().ToUpperInvariant() switch { "L" => "low", "N" => "normal", "H" => "high", _ => null };
        if (flag != "unknown" && source is not null && flag != source) warnings = warnings.Append("source_flag_conflict").Distinct().ToArray();
        return new(row.Id, flag, warnings);
    }

    private static bool OneSided(string? raw, char strict, char inclusive) =>
        raw?.Trim() is { Length: > 1 } text && (text[0] == strict || text[0] == inclusive) && text.IndexOfAny(['<', '>', '≤', '≥', '-', '–'], 1) < 0;

    internal LabInsight CreateInsight(LabReportVersion version, LabReportVerification verification, int currentVersionNumber,
        Guid relationshipId, Guid authorUserId, IReadOnlyList<LabReferenceComparison> comparisons, DateTimeOffset now)
    {
        // The caller holds the authorized report transaction and persists atomically.
        if (version.Id != verification.LabReportVersionId || version.VersionNumber != currentVersionNumber ||
            verification.RelationshipId != relationshipId || verification.VerifiedByUserId != authorUserId)
            throw new ResourceOperationException(409);
        var snapshot = JsonSerializer.Deserialize<LabReportSnapshot>(version.SnapshotJson, LabHttp.Json)!;
        if (snapshot.Results.Length == 0 || snapshot.Results.Any(x => x.ReviewStatus == "pending_review") || !snapshot.Results.Any(x => x.ReviewStatus == "accepted") ||
            comparisons.Count != snapshot.Results.Length || comparisons.Select(x => x.ResultId).Distinct().Count() != comparisons.Count ||
            comparisons.Any(x => !snapshot.Results.Any(r => r.Id == x.ResultId) || x.Flag is not ("low" or "normal" or "high" or "unknown")))
            throw new ResourceOperationException(422);
        return new LabInsight
        {
            LabReportVersionId = version.Id, RelationshipId = relationshipId, AuthorUserId = authorUserId,
            CreatedAt = RecordTime.Normalize(now), Method = "reference_rules", ModelVersion = null,
            Summary = $"Belgedeki referans aralıklarıyla karşılaştırma: {comparisons.Count(x => x.Flag == "low")} düşük, {comparisons.Count(x => x.Flag == "normal")} aralık içinde, {comparisons.Count(x => x.Flag == "high")} yüksek; {comparisons.Count(x => x.Flag == "unknown")} satır değerlendirilemedi.",
            LimitationsJson = JsonSerializer.Serialize(new[] { "Yalnız doğrulanan sürüm, belgedeki güvenilir iki taraflı aralıklar ve belgede tek taraflı yazılmış sınırlar (<200, >40) için geçerlidir.",
                $"Analit/birim kaynağı: {LabAnalyteUnits.Version}; yalnız listedeki tam kod, ad ve birim eşleşir.",
                "Birim dönüşümü, otomatik analit eşleştirmesi veya klinik eşik seçimi yapılmadı.", "Tanı, tedavi veya genel sağlık durumu değerlendirmesi değildir.",
                "Kaynak işaretiyle çelişkiler ve satır uyarıları uzman incelemesi gerektirir." }, LabHttp.Json)
        };
    }
}
