using System.Text.Json;
using SmartNutrition.Api.Features.LabReports;

// Read-only check of frozen gold against the PDF text layer (no provider, no model output).
// It shows whether a gold raw field is literally present on its page, which tells a model
// error apart from a gold/document mismatch. Pages without a text layer are "unknown".
static class GoldTextAudit
{
    internal static int Run(string root)
    {
        var sets = new[] {
            ("fixed146", Path.Combine(root, "output/u13-gemini-comparison/diverse"), "inputs/{0}.pdf"),
            ("unseen", Path.Combine(root, "tools/lab-gemini-validation/fixtures"), "{0}.pdf"),
            ("layouts", Path.Combine(root, "tools/lab-gemini-validation/fixtures/layouts"), null) };
        var report = new List<object>();
        foreach (var (stage, folder, pattern) in sets)
        {
            using var gold = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "gold.json")));
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "manifest.json")));
            foreach (var entry in manifest.RootElement.GetProperty("cases").EnumerateArray())
            {
                var id = entry.GetProperty("id").GetString()!;
                var file = pattern is null ? entry.GetProperty("file").GetString()! : string.Format(pattern, id);
                if (!file.EndsWith(".pdf")) continue;
                var bytes = File.ReadAllBytes(Path.Combine(folder, file)); var pages = entry.GetProperty("pages").GetInt32();
                var layer = LabGeminiOutput.PdfPageText(bytes, new LabReportDocument { MediaType = "application/pdf", PageCount = pages });
                int checkedFields = 0, missing = 0, unknown = 0; var examples = new List<string>();
                var position = 0;
                foreach (var row in gold.RootElement.GetProperty(id).EnumerateArray())
                {
                    position++;
                    var page = row.TryGetProperty("pageNumber", out var p) ? p.GetInt32() : (int?)null;
                    foreach (var field in new[] { "testName", "rawValue", "rawUnit", "rawReference" })
                    {
                        if (!row.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String) continue;
                        var candidates = page is { } n ? (layer?[n - 1] is { } one ? [one] : []) : layer?.Where(x => x is not null).Cast<string>().ToArray() ?? [];
                        if (candidates.Length == 0) { unknown++; continue; }
                        checkedFields++;
                        var tokens = value.GetString()!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(LabGeminiOutput.Compact).Where(x => x.Length > 0);
                        if (!candidates.Any(text => tokens.All(t => text.Contains(t, StringComparison.Ordinal))))
                        { missing++; if (examples.Count < 6) examples.Add($"row {position} {field}"); }
                    }
                }
                report.Add(new { stage, id, textPages = layer?.Count(x => x is not null) ?? 0, pages, checkedFields, goldFieldsNotInTextLayer = missing, fieldsOnPagesWithoutText = unknown, examples });
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }
}
