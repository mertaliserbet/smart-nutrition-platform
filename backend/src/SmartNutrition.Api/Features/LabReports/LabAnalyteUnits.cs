namespace SmartNutrition.Api.Features.LabReports;

// Reviewed source snapshot, 2026-12-01; UCUM specification 2.2 (2024-06-17).
// LOINC codes/names copyright Regenstrief Institute, Inc. and the LOINC Committee.
// https://loinc.org/license/ ; https://ucum.org/ucum
// This intentionally small list is not a name matcher or a unit conversion table.
internal static class LabAnalyteUnits
{
    internal sealed record Entry(string Code, string Name, string Label, string[] Units, string SourceUrl);
    private sealed record Manifest(string Version, string ReviewedAt, string LicenseUrl, string UcumSpecification, Entry[] Entries);
    private static readonly Manifest Source = Load();
    internal static string Version => Source.Version;
    internal static IReadOnlyList<Entry> Entries => Source.Entries;
    // The same immutable manifest is embedded in the API and web build. An
    // expert must explicitly identify the specimen/method/unit; OCR aliases do
    // not confer a LOINC identity and no numeric unit conversion happens here.
    internal static bool Matches(LabResult row) => Source.Entries.Any(entry => entry.Code == row.TestCode &&
        entry.Name == row.TestName && entry.Units.Contains(row.Unit, StringComparer.Ordinal));

    private static Manifest Load()
    {
        using var stream = typeof(LabAnalyteUnits).Assembly.GetManifestResourceStream("SmartNutrition.LabAnalytes.json")
            ?? throw new InvalidOperationException("Lab analyte manifest is missing.");
        var manifest = System.Text.Json.JsonSerializer.Deserialize<Manifest>(stream, LabHttp.Json)
            ?? throw new InvalidOperationException("Lab analyte manifest is invalid.");
        if (manifest.Version != "loinc-ucum-2026-12-01-v2" || manifest.Entries.Length is < 1 or > 200 ||
            manifest.Entries.Select(x => x.Code).Distinct(StringComparer.Ordinal).Count() != manifest.Entries.Length ||
            manifest.Entries.Any(x => string.IsNullOrWhiteSpace(x.Name) || string.IsNullOrWhiteSpace(x.Label) ||
                x.Units.Length == 0 || x.Units.Any(string.IsNullOrWhiteSpace) || x.SourceUrl != $"https://loinc.org/{x.Code}/"))
            throw new InvalidOperationException("Lab analyte manifest is invalid.");
        return manifest;
    }

    internal static void Refresh(LabResult row)
    {
        var warnings = System.Text.Json.JsonSerializer.Deserialize<string[]>(row.WarningsJson, LabHttp.Json)!;
        row.WarningsJson = System.Text.Json.JsonSerializer.Serialize(warnings.Where(x => x != "source_flag_conflict"), LabHttp.Json);
        var comparison = new LabReferenceRules().Compare(row, Matches(row));
        row.Flag = comparison.Flag;
        row.WarningsJson = System.Text.Json.JsonSerializer.Serialize(comparison.Warnings, LabHttp.Json);
    }
}
