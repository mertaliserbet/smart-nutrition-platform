using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using SmartNutrition.Api.Features.MealLogs;

namespace SmartNutrition.Api.Features.LabReports;

public sealed class LabExtractionException(string code, string? diagnosticCode = null) : Exception("Lab extraction could not be completed.")
{
    public string Code { get; } = code;
    internal string? DiagnosticCode { get; } = diagnosticCode;
}
public sealed record LabExtraction(string Json, string ParserVersion, string OcrVersion, string ModelVersion,
    string Coverage, IReadOnlyList<LabResult> Results);

// U10 is a private transport, not a trusted database writer. Keep the original evidence
// but only project fully checked fields into public/relational data.
internal static class LabExtractionValidator
{
    internal const int MaximumOutput = 8 * 1024 * 1024;
    internal static LabExtraction Parse(byte[] bytes, LabReportDocument document)
    {
        try
        {
            if (bytes.Length > MaximumOutput) throw new JsonException();
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 24 });
            var root = json.RootElement; var nodes = 0;
            Inspect(root, document.PageCount ?? 1, ref nodes);
            Fields(root, "adapterVersion parserVersion ocrVersion modelVersion mediaType coverage results pages warnings metrics");
            Text(root.GetProperty("adapterVersion"), 200, required: true);
            var parser = Text(root.GetProperty("parserVersion"), 200, required: true)!;
            var ocr = Text(root.GetProperty("ocrVersion"), 200, required: true)!;
            var model = Text(root.GetProperty("modelVersion"), 200, required: true)!;
            if (Text(root.GetProperty("mediaType"), 200) != document.MediaType) throw new JsonException();
            var coverage = Code(root.GetProperty("coverage"), "complete", "partial", "none");
            var pages = Array(root.GetProperty("pages"), 20);
            if (pages.Length != (document.PageCount ?? 1)) throw new JsonException();
            for (var i = 0; i < pages.Length; i++)
            {
                var p = pages[i];
                Fields(p, "pageNumber kind u9Route route warnings ocrSpans u9Evidence workingToOriginal originalSize workingSize");
                if (p.GetProperty("pageNumber").GetInt32() != i + 1) throw new JsonException();
                Code(p.GetProperty("kind"), "text", "raster", "mixed", "blank");
                Code(p.GetProperty("route"), "parsed", "partial", "unsupported", "ocr_required");
                Code(p.GetProperty("u9Route"), "parsed", "partial", "unsupported", "ocr_required");
                Warnings(p.GetProperty("warnings"));
                Array(p.GetProperty("ocrSpans"), 10000);
                Array(p.GetProperty("u9Evidence"), 10000);
            }
            var globalWarnings = Warnings(root.GetProperty("warnings"));
            var rows = Array(root.GetProperty("results"), 1000);
            if (coverage == "none" && rows.Length != 0 || coverage != "none" && rows.Length == 0) throw new JsonException();
            var results = new List<LabResult>(); var positions = new HashSet<int>();
            foreach (var row in rows)
            {
                Fields(row, "position testCode testName rawValue value comparator rawUnit unit rawReference referenceLow referenceHigh sourceFlag flag sourceDate sourceAt dateRaw dateKind source reviewStatus reviewReason warnings sourceAnchors rawCells");
                var position = row.GetProperty("position").GetInt32();
                if (position < 0 || position >= rows.Length || !positions.Add(position)) throw new JsonException();
                var result = new LabResult
                {
                    Position = position, LabReportId = document.LabReportId,
                    TestCode = Text(row.GetProperty("testCode"), 200), TestName = Text(row.GetProperty("testName"), 200),
                    RawValue = Text(row.GetProperty("rawValue"), 2000), Value = Decimal(row.GetProperty("value")),
                    Comparator = NullableCode(row.GetProperty("comparator"), "equal", "less_than", "less_than_or_equal", "greater_than", "greater_than_or_equal"),
                    RawUnit = Text(row.GetProperty("rawUnit"), 2000), Unit = Text(row.GetProperty("unit"), 200),
                    RawReference = Text(row.GetProperty("rawReference"), 2000), ReferenceLow = Decimal(row.GetProperty("referenceLow")),
                    ReferenceHigh = Decimal(row.GetProperty("referenceHigh")), SourceFlag = Text(row.GetProperty("sourceFlag"), 2000),
                    SourceDate = Date(row.GetProperty("sourceDate")), SourceAt = Instant(row.GetProperty("sourceAt")),
                    DateRaw = Text(row.GetProperty("dateRaw"), 2000), DateKind = Code(row.GetProperty("dateKind"), "collection", "result", "unknown"),
                    Source = Code(row.GetProperty("source"), "pdf_text", "ocr")
                };
                if (result.SourceDate != null && result.SourceAt != null) throw new JsonException();
                Code(row.GetProperty("flag"), "unknown"); Code(row.GetProperty("reviewStatus"), "pending_review");
                if (row.GetProperty("reviewReason").ValueKind != JsonValueKind.Null) throw new JsonException();
                var anchors = Array(row.GetProperty("sourceAnchors"), 10000);
                if (anchors.Length == 0) throw new JsonException();
                foreach (var anchor in anchors)
                {
                    Anchor(anchor, pages.Length);
                    var kind = pages[anchor.GetProperty("pageNumber").GetInt32() - 1].GetProperty("kind").GetString();
                    if (result.Source == "pdf_text" && (document.MediaType != "application/pdf" || kind is not ("text" or "mixed")) ||
                        result.Source == "ocr" && kind is not ("raster" or "mixed")) throw new JsonException();
                }
                Array(row.GetProperty("rawCells"), 10000);
                // Page/document warnings must be visible to the reviewing expert too.
                result.WarningsJson = JsonSerializer.Serialize(Warnings(row.GetProperty("warnings")).Concat(globalWarnings).Distinct().Order().ToArray(), LabHttp.Json);
                result.SourceAnchorsJson = row.GetProperty("sourceAnchors").GetRawText();
                results.Add(result);
            }
            return new(System.Text.Encoding.UTF8.GetString(bytes), parser, ocr, model, coverage, results.OrderBy(x => x.Position).ToArray());
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or OverflowException or KeyNotFoundException or ArgumentException)
        { throw new LabExtractionException("internal_error"); }
    }

    internal static decimal? Decimal(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Null) return null;
        var text = Text(element, 128, required: true)!;
        if (!Regex.IsMatch(text, @"^-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[Ee][+-]?[0-9]+)?$", RegexOptions.CultureInvariant)) throw new JsonException();
        var parts = text.TrimStart('-').Split('e', 'E');
        var exponent = parts.Length == 2 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 0;
        var fraction = parts[0].IndexOf('.');
        var scale = checked((fraction < 0 ? 0 : parts[0].Length - fraction - 1) - exponent);
        var digits = parts[0].Replace(".", "").TrimStart('0');
        if (digits.Length == 0) return 0m;
        while (scale > 0 && digits.EndsWith('0')) { digits = digits[..^1]; scale--; }
        if (scale < -28 || scale > 28 || digits.Length + Math.Max(0, -scale) > 29) throw new JsonException();
        var coefficient = BigInteger.Parse(digits, CultureInfo.InvariantCulture);
        if (scale < 0) { coefficient *= BigInteger.Pow(10, -scale); scale = 0; }
        if (coefficient > (BigInteger.One << 96) - 1) throw new JsonException();
        // decimal.Parse may round a 29+ significant digit input. Build its bits instead.
        return new decimal((int)(uint)(coefficient & uint.MaxValue), (int)(uint)((coefficient >> 32) & uint.MaxValue),
            (int)(uint)(coefficient >> 64), text[0] == '-', (byte)scale);
    }
    private static string? Text(JsonElement e, int max, bool required = false)
    {
        if (e.ValueKind == JsonValueKind.Null && !required) return null;
        if (e.ValueKind != JsonValueKind.String) throw new JsonException();
        var s = e.GetString()!;
        if (s.Contains('\0') || s.EnumerateRunes().Count() > max || required && string.IsNullOrWhiteSpace(s)) throw new JsonException();
        return s;
    }
    private static string Code(JsonElement e, params string[] values) => values.Contains(Text(e, 200, true), StringComparer.Ordinal) ? e.GetString()! : throw new JsonException();
    private static string? NullableCode(JsonElement e, params string[] values) => e.ValueKind == JsonValueKind.Null ? null : Code(e, values);
    private static DateOnly? Date(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : DateOnly.TryParseExact(Text(e, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : throw new JsonException();
    private static DateTimeOffset? Instant(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : MealLogInstantJsonConverter.TryParse(Text(e, 40), out var instant) ? instant.ToUniversalTime() : throw new JsonException();
    private static JsonElement[] Array(JsonElement e, int max)
    {
        if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() > max) throw new JsonException();
        return e.EnumerateArray().ToArray();
    }
    private static string[] Warnings(JsonElement e) => Array(e, 128).Select(x =>
    {
        var code = Text(x, 128, true)!;
        return Regex.IsMatch(code, "^[a-z][a-z0-9_]*$", RegexOptions.CultureInvariant) ? code : throw new JsonException();
    }).ToArray();
    private static void Fields(JsonElement e, string allowed)
    {
        if (e.ValueKind != JsonValueKind.Object || e.EnumerateObject().Any(p => !allowed.Split(' ').Contains(p.Name, StringComparer.Ordinal))) throw new JsonException();
    }
    private static void Anchor(JsonElement e, int pages)
    {
        Fields(e, "pageNumber bbox");
        var page = e.GetProperty("pageNumber").GetInt32(); var box = Array(e.GetProperty("bbox"), 4);
        if (page < 1 || page > pages || box.Length != 4) throw new JsonException();
        var values = box.Select(n => n.ValueKind == JsonValueKind.Number && n.TryGetDecimal(out var d) && d >= 0 && d <= 1 ? d : throw new JsonException()).ToArray();
        if (values[0] > values[2] || values[1] > values[3]) throw new JsonException();
    }
    private static void Inspect(JsonElement e, int pages, ref int nodes)
    {
        if (++nodes > 350000) throw new JsonException();
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var p in e.EnumerateObject())
                {
                    if (p.Name.Length > 64 || !names.Add(p.Name)) throw new JsonException();
                    if (p.Name == "sourceAnchor") Anchor(p.Value, pages);
                    if (p.Name == "score" && (!p.Value.TryGetDouble(out var score) || !double.IsFinite(score) || score < 0 || score > 1)) throw new JsonException();
                    Inspect(p.Value, pages, ref nodes);
                }
                break;
            case JsonValueKind.Array:
                if (e.GetArrayLength() > 10000) throw new JsonException();
                foreach (var child in e.EnumerateArray()) Inspect(child, pages, ref nodes);
                break;
            case JsonValueKind.String: Text(e, 2000); break;
            case JsonValueKind.Number:
                if (!e.TryGetDouble(out var number) || !double.IsFinite(number) || Math.Abs(number) > 1e10) throw new JsonException();
                break;
        }
    }
}
