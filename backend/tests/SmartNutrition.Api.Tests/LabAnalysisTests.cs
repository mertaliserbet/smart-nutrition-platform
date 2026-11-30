using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SmartNutrition.Api.Features.LabReports;

namespace SmartNutrition.Api.Tests;

public sealed class LabAnalysisTests
{
    internal static LabReportDocument Document() => new() { Id = Guid.NewGuid(), LabReportId = Guid.NewGuid(), PageCount = 1, MediaType = "application/pdf" };
    internal static JsonObject Evidence(string coverage = "complete") => JsonNode.Parse("""
        {"adapterVersion":"u10/test","parserVersion":"u9/test","ocrVersion":"paddle/test","modelVersion":"synthetic-model",
         "mediaType":"application/pdf","coverage":"complete",
         "results":[{"position":0,"testCode":"S01","testName":"Synthetic analyte","rawValue":"1.25e-3","value":"0.00125",
          "comparator":"equal","rawUnit":"mg/L","unit":"mg/L","rawReference":"-1 - 2","referenceLow":"-1","referenceHigh":"2",
          "sourceFlag":"H","flag":"unknown","sourceDate":"2026-11-29","sourceAt":null,"dateRaw":"29.11.2026","dateKind":"unknown",
          "source":"pdf_text","reviewStatus":"pending_review","reviewReason":null,"warnings":[],"sourceAnchors":[{"pageNumber":1,"bbox":[0.1,0.2,0.8,0.3]}],
          "rawCells":[{"text":"Synthetic raw evidence","sourceAnchor":{"pageNumber":1,"bbox":[0.1,0.2,0.8,0.3]},"cells":{"rawValue":"1.25e-3"}}]}],
         "pages":[{"pageNumber":1,"kind":"text","u9Route":"parsed","route":"parsed","warnings":[],"ocrSpans":[],"u9Evidence":[]}],
         "warnings":[],"metrics":{"modelLoadSeconds":0,"ocrPages":0,"textPages":1,"pageSeconds":[],"renderPixels":0,"hostWallSeconds":0.1,"outputBytes":1000}}
        """)!.AsObject().WithCoverage(coverage);

    internal static LabExtraction Extract(JsonObject? evidence = null, LabReportDocument? document = null) =>
        LabExtractionValidator.Parse(Encoding.UTF8.GetBytes((evidence ?? Evidence()).ToJsonString()), document ?? Document());

    internal static JsonObject EvidenceFor(LabReportDocument document, string coverage = "complete")
    {
        var evidence = Evidence(coverage); evidence["mediaType"] = document.MediaType;
        if (document.MediaType != "application/pdf")
        {
            evidence["results"]![0]!["source"] = "ocr"; evidence["pages"]![0]!["kind"] = "raster";
            evidence["pages"]![0]!["u9Route"] = "ocr_required";
            evidence["metrics"]!["ocrPages"] = 1; evidence["metrics"]!["textPages"] = 0;
        }
        return evidence;
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("-0.00125", "-0.00125")]
    [InlineData("1.25E-3", "0.00125")]
    [InlineData("79228162514264337593543950335", "79228162514264337593543950335")]
    [InlineData("1.0000000000000000000000000000000", "1")]
    [InlineData("0.0000000000000000000000000001", "0.0000000000000000000000000001")]
    public void DecimalStringsAreConvertedWithoutRounding(string wire, string expected)
    {
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(wire));
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), LabExtractionValidator.Decimal(json.RootElement));
    }

    [Theory]
    [InlineData("79228162514264337593543950336")]
    [InlineData("0.00000000000000000000000000001")]
    [InlineData("1.00000000000000000000000000001")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1,25")]
    [InlineData("1e99999999999999")]
    public void DecimalOverflowPrecisionLossAndNonfiniteValuesAreRejected(string wire)
    {
        var evidence = Evidence(); evidence["results"]![0]!["value"] = wire;
        Assert.Equal("internal_error", Assert.Throws<LabExtractionException>(() => Extract(evidence)).Code);
    }

    [Fact]
    public void DraftProjectionPreservesRawFieldsDatesSourcesVersionsAndEvidence()
    {
        var result = Extract(); var row = Assert.Single(result.Results);
        Assert.Equal(0.00125m, row.Value); Assert.Equal("1.25e-3", row.RawValue); Assert.Equal("H", row.SourceFlag);
        Assert.Equal("unknown", row.Flag); Assert.Equal("pending_review", row.ReviewStatus);
        Assert.Equal(new DateOnly(2026, 11, 29), row.SourceDate); Assert.Null(row.SourceAt);
        Assert.Contains("Synthetic raw evidence", result.Json); Assert.Contains("bbox", row.SourceAnchorsJson);
        Assert.Equal("u9/test", result.ParserVersion); Assert.Equal("paddle/test", result.OcrVersion); Assert.Equal("synthetic-model", result.ModelVersion);
    }

    [Fact]
    public void PartialDocumentWarningsReachRowsAndNoneIsOnlyTechnicalCoverage()
    {
        var evidence = Evidence("partial"); evidence["warnings"] = new JsonArray("unsupported_document_layout");
        Assert.Contains("unsupported_document_layout", Extract(evidence).Results.Single().WarningsJson);
        evidence["coverage"] = "none"; Assert.Throws<LabExtractionException>(() => Extract(evidence));
        evidence["results"] = new JsonArray(); Assert.Empty(Extract(evidence).Results);
    }

    [Fact]
    public void UntrustedEnumsDatesAnchorsPositionsCountsAndTextAreRejected()
    {
        Action<JsonObject>[] mutations =
        [
            e => e["results"]![0]!["source"] = "manual", e => e["results"]![0]!["source"] = "ocr", e => e["results"]![0]!["flag"] = "normal",
            e => e["results"]![0]!["reviewStatus"] = "accepted", e => e["results"]![0]!["position"] = -1,
            e => e["results"]![0]!["position"] = 1, e => e["results"]![0]!["sourceDate"] = "2026-02-30",
            e => e["results"]![0]!["sourceAt"] = "2026-11-29T12:00:00", e => e["results"]![0]!["sourceAt"] = "2026-11-29T12:00:00Z",
            e => e["results"]![0]!["testName"] = new string('x', 201), e => e["results"]![0]!["rawValue"] = "secret\0value",
            e => e["results"]![0]!["sourceAnchors"]![0]!["pageNumber"] = 2,
            e => e["results"]![0]!["sourceAnchors"]![0]!["bbox"] = new JsonArray(0.1, 0.2, 1.1, 0.4),
            e => e["results"]![0]!["sourceAnchors"]![0]!["bbox"] = new JsonArray(0.8, 0.2, 0.1, 0.4),
            e => e["results"]![0]!["warnings"] = new JsonArray("health value 123"),
            e => e["results"]![0]!["extra"] = true, e => e["results"]!.AsArray().Add(e["results"]![0]!.DeepClone()),
            e => e["metrics"]!["hostWallSeconds"] = JsonNode.Parse("1e999"), e => e["pages"] = new JsonArray()
        ];
        foreach (var mutate in mutations) { var evidence = Evidence(); mutate(evidence); Assert.Throws<LabExtractionException>(() => Extract(evidence)); }
        var bytes = Encoding.UTF8.GetBytes(Evidence().ToJsonString().Replace("\"position\":0", "\"position\":0,\"position\":0"));
        Assert.Throws<LabExtractionException>(() => LabExtractionValidator.Parse(bytes, Document()));
    }

    [Theory]
    [InlineData("accepted", "equal", 0, -1, 2, true, "normal")]
    [InlineData("accepted", "equal", -1, -1, 2, true, "normal")]
    [InlineData("accepted", "equal", 2, -1, 2, true, "normal")]
    [InlineData("accepted", "equal", -2, -1, 2, true, "low")]
    [InlineData("accepted", "equal", 3, -1, 2, true, "high")]
    [InlineData("accepted", "less_than", 0, -1, 2, true, "unknown")]
    [InlineData("pending_review", "equal", 0, -1, 2, true, "unknown")]
    [InlineData("excluded", "equal", 0, -1, 2, true, "unknown")]
    [InlineData("accepted", "equal", 0, 2, -1, true, "unknown")]
    [InlineData("accepted", "equal", 0, -1, 2, false, "unknown")]
    public void ReferenceRulesRequireReviewedTrustedExactNumbersAndInclusiveTwoSidedRanges(string review, string comparator,
        int value, int low, int high, bool trusted, string expected)
    {
        var row = Extract().Results.Single(); row.ReviewStatus = review; row.Comparator = comparator;
        row.Value = value; row.ReferenceLow = low; row.ReferenceHigh = high;
        var comparison = new LabReferenceRules().Compare(row, trusted); Assert.Equal(expected, comparison.Flag);
        if (expected is "normal" or "low") Assert.Contains("source_flag_conflict", comparison.Warnings);
        Assert.Equal("H", row.SourceFlag);
        row.Unit = null; Assert.Equal("unknown", new LabReferenceRules().Compare(row, true).Flag);
        row.Unit = "mg/L"; row.ReferenceLow = null; Assert.Equal("unknown", new LabReferenceRules().Compare(row, true).Flag);
    }

    [Fact]
    public void ReferenceInsightRequiresCurrentVerifiedReviewedSnapshotAndKeepsLimitations()
    {
        var row = Extract().Results.Single(); row.ReviewStatus = "accepted";
        var version = new LabReportVersion { VersionNumber = 2,
            SnapshotJson = JsonSerializer.Serialize(new LabReportSnapshot(null, null, null, [LabResultResponse.From(row)]), LabHttp.Json) };
        var verification = new LabReportVerification { LabReportVersionId = version.Id, RelationshipId = Guid.NewGuid(), VerifiedByUserId = Guid.NewGuid() };
        var rules = new LabReferenceRules(); var comparison = rules.Compare(row, true);
        var insight = rules.CreateInsight(version, verification, 2, verification.RelationshipId, verification.VerifiedByUserId, [comparison], DateTimeOffset.UtcNow);
        Assert.Equal("reference_rules", insight.Method); Assert.Null(insight.ModelVersion); Assert.Equal(version.Id, insight.LabReportVersionId);
        Assert.Contains(JsonSerializer.Deserialize<string[]>(insight.LimitationsJson)!, text => text.StartsWith("Tanı", StringComparison.Ordinal));
        Assert.Contains("source_flag_conflict", comparison.Warnings);
        Assert.Throws<SmartNutrition.Api.Features.Relationships.ResourceOperationException>(() => rules.CreateInsight(version, verification, 3, verification.RelationshipId, verification.VerifiedByUserId, [comparison], DateTimeOffset.UtcNow));
        Assert.Throws<SmartNutrition.Api.Features.Relationships.ResourceOperationException>(() => rules.CreateInsight(version, verification, 2, Guid.NewGuid(), verification.VerifiedByUserId, [comparison], DateTimeOffset.UtcNow));
        row.ReviewStatus = "pending_review";
        version.SnapshotJson = JsonSerializer.Serialize(new LabReportSnapshot(null, null, null, [LabResultResponse.From(row)]), LabHttp.Json);
        Assert.Throws<SmartNutrition.Api.Features.Relationships.ResourceOperationException>(() => rules.CreateInsight(version, verification, 2, verification.RelationshipId, verification.VerifiedByUserId, [comparison], DateTimeOffset.UtcNow));
    }
}

internal static class LabEvidenceExtensions
{
    internal static JsonObject WithCoverage(this JsonObject value, string coverage) { value["coverage"] = coverage; return value; }
}
