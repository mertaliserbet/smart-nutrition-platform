using System.Text.Json;
using System.Text.Json.Nodes;
using SmartNutrition.Api.Features.LabReports;
using static SmartNutrition.Api.Tests.GeminiLabExtractionTests;

namespace SmartNutrition.Api.Tests;

// Layout fixtures are fictional and hand-authored (tools/lab-gemini-validation/LayoutFixtures.cs).
// These tests use development fixtures only; holdout fixtures are reserved for evaluation.
public sealed class LabGeminiLayoutTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "LabFixtures", "layouts");
    private static JsonElement Manifest() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Folder, "manifest.json"))).RootElement.GetProperty("cases");
    private static JsonElement Case(string id) => Manifest().EnumerateArray().Single(x => x.GetProperty("id").GetString() == id);
    private static (byte[] Bytes, LabReportDocument Document) Load(string id)
    {
        var entry = Case(id); var bytes = File.ReadAllBytes(Path.Combine(Folder, entry.GetProperty("file").GetString()!));
        var document = Document(bytes); document.MediaType = entry.GetProperty("mediaType").GetString()!;
        document.PageCount = document.MediaType == "application/pdf" ? entry.GetProperty("pages").GetInt32() : null;
        return (bytes, document);
    }
    // A model response that equals the independently authored gold rows.
    private static JsonObject Perfect(string id)
    {
        var gold = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "gold.json")))![id]!.AsArray();
        return new JsonObject { ["rows"] = new JsonArray(gold.Select(row => (JsonNode)new JsonObject
        {
            ["testName"] = row!["testName"]?.DeepClone(), ["rawValue"] = row["rawValue"]?.DeepClone(), ["rawUnit"] = row["rawUnit"]?.DeepClone(),
            ["rawReference"] = row["rawReference"]?.DeepClone(), ["sourceFlag"] = row["sourceFlag"]?.DeepClone(), ["dateRaw"] = row["dateRaw"]?.DeepClone(),
            ["dateKind"] = row["dateKind"]?.DeepClone() ?? "unknown", ["pageNumber"] = row["pageNumber"]!.DeepClone()
        }).ToArray()) };
    }
    private static LabExtraction Parse(string id, JsonObject output)
    {
        var (bytes, document) = Load(id);
        return LabGeminiOutput.Parse(output.ToJsonString(), document, "test-model", LabGeminiOutput.PdfPageText(bytes, document));
    }
    private static string[] Warnings(LabResult row) => JsonSerializer.Deserialize<string[]>(row.WarningsJson)!;

    [Fact]
    public void EveryLayoutFixturePassesUploadInspectionAndTheReviewedSyntheticGate()
    {
        var policy = new LabSyntheticDocumentPolicy(new TestEnvironment("Development"));
        var production = new LabSyntheticDocumentPolicy(new TestEnvironment("Production"));
        foreach (var entry in Manifest().EnumerateArray())
        {
            var id = entry.GetProperty("id").GetString()!; var (bytes, document) = Load(id);
            var inspection = LabDocumentInspector.Inspect(bytes);
            // The 533x295 phone photo is the low-resolution case the upload quality gate now rejects.
            if (id == "holdout-01-phone-photo-jpeg") { Assert.Equal(new LabDocumentInspection(422, Code: LabImageQuality.Code), inspection); continue; }
            Assert.Equal(200, inspection.Status); Assert.Equal(document.MediaType, inspection.MediaType); Assert.Equal(document.PageCount, inspection.PageCount);
            Assert.True(policy.Allows(document), id); Assert.False(production.Allows(document), id);
            // Same bytes but one altered byte never pass the gate.
            var altered = (byte[])bytes.Clone(); altered[^1] ^= 1;
            Assert.Throws<LabExtractionException>(() => policy.RequireBytes(altered, document));
            // Fixture bytes are kept as uploaded only in Development, so re-encoding cannot break the gate.
            Assert.True(policy.IsFixture(bytes, document.MediaType), id); Assert.False(production.IsFixture(bytes, document.MediaType), id);
            Assert.False(policy.IsFixture(altered, document.MediaType), id);
        }
    }

    [Fact]
    public void TextLayerIsReadOnlyForPdfPagesThatHaveOne()
    {
        var (text, textDocument) = Load("dev-01-text-borderless-reordered");
        var layer = LabGeminiOutput.PdfPageText(text, textDocument)!;
        Assert.Contains(LabGeminiOutput.Compact("Açlık kan şekeri"), layer[0]); Assert.Contains("0,84", layer[0]);
        var (scan, scanDocument) = Load("dev-03-scanned-skewed-continued");
        Assert.All(LabGeminiOutput.PdfPageText(scan, scanDocument)!, page => Assert.Null(page));
        var (mixed, mixedDocument) = Load("dev-04-mixed-irrelevant-middle");
        var pages = LabGeminiOutput.PdfPageText(mixed, mixedDocument)!;
        Assert.NotNull(pages[0]); Assert.NotNull(pages[1]); Assert.Null(pages[2]);
        var (image, imageDocument) = Load("dev-02-screenshot-png");
        Assert.Null(LabGeminiOutput.PdfPageText(image, imageDocument));
    }

    [Theory]
    [InlineData("dev-01-text-borderless-reordered")]
    [InlineData("dev-02-screenshot-png")]
    [InlineData("dev-03-scanned-skewed-continued")]
    public void CorrectTranscriptionGetsNoSourceMismatchWarningButStaysUnverified(string id)
    {
        var result = Parse(id, Perfect(id));
        foreach (var row in result.Results)
        {
            var warnings = Warnings(row);
            Assert.DoesNotContain("source_text_not_found", warnings); Assert.DoesNotContain("source_page_mismatch", warnings);
            Assert.DoesNotContain("duplicate_row_unconfirmed", warnings); Assert.DoesNotContain("pages_without_rows", warnings);
            Assert.Contains("external_extraction_unverified", warnings); Assert.Contains("source_unit_unverified", warnings);
            Assert.Equal("pending_review", row.ReviewStatus); Assert.Equal("unknown", row.Flag); Assert.Null(row.TestCode);
        }
        Assert.Equal("partial", result.Coverage);
    }

    [Fact]
    public void TextLayerMismatchesAreShownToTheReviewerWithoutRejectingTheDraft()
    {
        const string id = "dev-01-text-borderless-reordered";
        var output = Perfect(id); var rows = output["rows"]!.AsArray();
        rows[1]!["rawValue"] = "0,48";             // transposed digits
        rows[4]!["rawUnit"] = "mmoI/L";             // I/l look-alike
        rows.Add(rows[5]!.DeepClone());             // duplicated row
        var sameNameOtherValue = rows[0]!.DeepClone(); sameNameOtherValue["rawValue"] = "139"; rows.Add(sameNameOtherValue);
        var result = Parse(id, output).Results;
        // A same-name row with different printed fields (e.g. a second date column) is not a duplicate.
        Assert.DoesNotContain("duplicate_row_unconfirmed", Warnings(result[7]));
        Assert.Contains("source_text_not_found", Warnings(result[1])); Assert.Contains("source_text_not_found", Warnings(result[4]));
        Assert.DoesNotContain("duplicate_row_unconfirmed", Warnings(result[5])); Assert.Contains("duplicate_row_unconfirmed", Warnings(result[6]));
        Assert.DoesNotContain("source_text_not_found", Warnings(result[0]));
        Assert.Equal("0,48", result[1].RawValue); // raw model text is kept for the reviewer, not corrected
    }

    [Fact]
    public void WrongPageNumberAndSilentlySkippedPagesAreVisible()
    {
        const string id = "dev-04-mixed-irrelevant-middle";
        var output = Perfect(id); output["rows"]![0]!["pageNumber"] = 2;
        var result = Parse(id, output);
        Assert.Contains("source_page_mismatch", Warnings(result.Results[0]));
        // Page 2 (irrelevant) has no rows in the gold either: the expert is told to check it.
        Assert.All(Parse(id, Perfect(id)).Results, row => Assert.Contains("pages_without_rows", Warnings(row)));
        using var evidence = JsonDocument.Parse(Parse(id, Perfect(id)).Json);
        Assert.Contains("no_rows_extracted", evidence.RootElement.GetProperty("pages")[1].GetProperty("warnings").EnumerateArray().Select(x => x.GetString()));
        // Dropping every page-3 row (raster continuation) is also reported, not a clean success.
        var skipped = Perfect(id); var kept = skipped["rows"]!.AsArray().Where(r => r!["pageNumber"]!.GetValue<int>() == 1).Select(r => r!.DeepClone()).ToArray();
        skipped["rows"] = new JsonArray(kept);
        Assert.All(Parse(id, skipped).Results, row => Assert.Contains("pages_without_rows", Warnings(row)));
    }

    [Fact]
    public void NonLabDocumentWithNoRowsIsAControlledRejection()
    {
        var error = Assert.Throws<LabExtractionException>(() => Parse("dev-05-non-lab-menu", new JsonObject { ["rows"] = new JsonArray() }));
        Assert.Equal("unsupported_document_layout", error.Code);
    }

    [Fact]
    public async Task PhotosAreReadTwiceAndOnlyRowsTheReadsDisagreeOnAreFlagged()
    {
        var (bytes, document) = Load("dev-02-screenshot-png");
        var second = Perfect("dev-02-screenshot-png"); var rows = second["rows"]!.AsArray();
        rows[1]!["rawValue"] = "3.1"; // separator only: same number, not a disagreement
        rows[6]!["rawValue"] = "38,6"; // a misread digit
        var calls = 0;
        var handler = new Reply((_, _) => Task.FromResult(Ok(Envelope(Interlocked.Increment(ref calls) == 1 ? Perfect("dev-02-screenshot-png") : second))));
        var result = (await Client(handler).ExtractAsync(bytes, document, default)).Results;
        Assert.Equal(2, calls);
        Assert.Contains("second_read_mismatch", Warnings(result[6]));
        Assert.All(result.Where(row => row.Position != 6), row => Assert.DoesNotContain("second_read_mismatch", Warnings(row)));
        Assert.All(result, row => Assert.DoesNotContain("second_read_unavailable", Warnings(row)));

        // A PDF with a text layer is cross-checked against it instead and read once.
        var (text, textDocument) = Load("dev-01-text-borderless-reordered"); calls = 0;
        handler = new Reply((_, _) => { Interlocked.Increment(ref calls); return Task.FromResult(Ok(Envelope(Perfect("dev-01-text-borderless-reordered")))); });
        await Client(handler).ExtractAsync(text, textDocument, default);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void AMissingOrLongerSecondReadIsShownToTheReviewer()
    {
        var (_, document) = Load("dev-02-screenshot-png"); var first = Perfect("dev-02-screenshot-png").ToJsonString();
        var unavailable = LabGeminiOutput.Parse(first, document, "test-model", null, doubleRead: true, secondText: null).Results;
        Assert.All(unavailable, row => Assert.Contains("second_read_unavailable", Warnings(row)));
        Assert.All(unavailable, row => Assert.DoesNotContain("second_read_mismatch", Warnings(row)));

        var longer = Perfect("dev-02-screenshot-png"); var extra = longer["rows"]![0]!.DeepClone(); extra["testName"] = "Fictional extra";
        longer["rows"]!.AsArray().Add(extra);
        var flagged = LabGeminiOutput.Parse(first, document, "test-model", null, doubleRead: true, secondText: longer.ToJsonString()).Results;
        Assert.All(flagged, row => Assert.Contains("second_read_extra_rows", Warnings(row)));
        Assert.All(flagged, row => Assert.DoesNotContain("second_read_mismatch", Warnings(row)));
    }
}
