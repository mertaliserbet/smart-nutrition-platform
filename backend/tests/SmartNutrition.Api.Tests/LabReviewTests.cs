using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using SmartNutrition.Api.Features.LabReports;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Tests;

public sealed class LabReviewTests
{
    [Fact]
    public void ReviewedCatalogRequiresExactIdentityAndNeverConvertsUnitsOrAcceptsAliases()
    {
        Assert.Equal(31, LabAnalyteUnits.Entries.Count);
        foreach (var entry in LabAnalyteUnits.Entries)
        foreach (var unit in entry.Units)
        {
            var row = new LabResult { TestCode = entry.Code, TestName = entry.Name, Unit = unit,
                RawValue = "3", Value = 3, Comparator = "equal", ReferenceLow = 1, ReferenceHigh = 2 };
            Assert.True(LabAnalyteUnits.Matches(row));
            LabAnalyteUnits.Refresh(row); Assert.Equal("unknown", row.Flag);
            LabReviewContent.Review(row, Read<LabResultChange>("{\"operation\":\"update\",\"reviewStatus\":\"accepted\"}"));
            Assert.Equal("high", row.Flag);
            row.TestName = entry.Label; LabAnalyteUnits.Refresh(row); Assert.Equal("unknown", row.Flag);
            row.TestName = entry.Name; row.Unit = "unreviewed/unit";
            LabAnalyteUnits.Refresh(row); Assert.Equal("unknown", row.Flag);
            Assert.Equal(3, row.Value);
        }
        Assert.Equal("loinc-ucum-2026-12-17-v3", LabAnalyteUnits.Version);
    }

    [Theory]
    [InlineData("2345-7", "Glucose [Mass/volume] in Serum or Plasma", "mg/dL", "equal", 0, "low")]
    [InlineData("2345-7", "Glucose [Mass/volume] in Serum or Plasma", "mg/dL", "equal", 1, "normal")]
    [InlineData("2951-2", "Sodium [Moles/volume] in Serum or Plasma", "mmol/L", "equal", 3, "high")]
    [InlineData("2345-7", "Glucose [Mass/volume] in Serum or Plasma", "mmol/L", "equal", 3, "unknown")]
    [InlineData("2345-7", "Synthetic wrong analyte", "mg/dL", "equal", 3, "unknown")]
    [InlineData("2345-7", "Glucose [Mass/volume] in Serum or Plasma", "mg/dL", "less_than", 3, "unknown")]
    public void ReviewedExactSourceIdentityUsesOnlyTheRecordedTwoSidedReference(string code, string name, string unit, string comparator, int value, string expected)
    {
        var row = new LabResult { TestCode = code, TestName = name, Unit = unit, Comparator = comparator, Value = value,
            RawValue = value.ToString(System.Globalization.CultureInfo.InvariantCulture), ReferenceLow = 1, ReferenceHigh = 2 };
        LabReviewContent.Review(row, Read<LabResultChange>("{\"operation\":\"update\",\"reviewStatus\":\"accepted\"}"));
        Assert.Equal(expected, row.Flag);
        row.ReferenceLow = null; LabAnalyteUnits.Refresh(row); Assert.Equal("unknown", row.Flag);
    }

    [Theory]
    [InlineData("2093-3", "Cholesterol [Mass/volume] in Serum or Plasma", "<200", null, 200.0, 199.9, "normal")]
    [InlineData("2093-3", "Cholesterol [Mass/volume] in Serum or Plasma", "< 200", null, 200.0, 200.0, "normal")]
    [InlineData("2093-3", "Cholesterol [Mass/volume] in Serum or Plasma", "<200", null, 200.0, 241.0, "high")]
    [InlineData("2571-8", "Triglyceride [Mass/volume] in Serum or Plasma", "≤150", null, 150.0, 151.0, "high")]
    [InlineData("2085-9", "Cholesterol in HDL [Mass/volume] in Serum or Plasma", ">40", 40.0, null, 38.0, "low")]
    [InlineData("2085-9", "Cholesterol in HDL [Mass/volume] in Serum or Plasma", "≥40", 40.0, null, 52.0, "normal")]
    [InlineData("4548-4", "Hemoglobin A1c/Hemoglobin.total in Blood", "<5,7", null, 5.7, 6.1, "high")]
    // A lost bound is not a one-sided range: the text must say so.
    [InlineData("2093-3", "Cholesterol [Mass/volume] in Serum or Plasma", "120 - 200", null, 200.0, 241.0, "unknown")]
    [InlineData("2093-3", "Cholesterol [Mass/volume] in Serum or Plasma", null, null, 200.0, 241.0, "unknown")]
    [InlineData("2085-9", "Cholesterol in HDL [Mass/volume] in Serum or Plasma", "<40", 40.0, null, 38.0, "unknown")]
    [InlineData("2093-3", "Cholesterol [Mass/volume] in Serum or Plasma", "<200 >100", null, 200.0, 241.0, "unknown")]
    public void OneSidedReferenceFlagsOnlyWhenTheDocumentTextIsOneSided(string code, string name, string? raw, double? low, double? high, double value, string expected)
    {
        var row = new LabResult { TestCode = code, TestName = name, Unit = code == "4548-4" ? "%" : "mg/dL", Comparator = "equal", Value = (decimal)value,
            RawValue = value.ToString(System.Globalization.CultureInfo.InvariantCulture), RawReference = raw,
            ReferenceLow = (decimal?)low, ReferenceHigh = (decimal?)high };
        LabReviewContent.Review(row, Read<LabResultChange>("{\"operation\":\"update\",\"reviewStatus\":\"accepted\"}"));
        Assert.Equal(expected, row.Flag);
    }

    [Fact]
    public void NewSourceFlagConflictNeedsReviewReasonAndExclusionCannotRetainAComputedFlag()
    {
        var row = new LabResult { TestCode = "2345-7", TestName = "Glucose [Mass/volume] in Serum or Plasma", Unit = "mg/dL", Comparator = "equal",
            Value = 3, RawValue = "3", ReferenceLow = 1, ReferenceHigh = 2, SourceFlag = "N" };
        Assert.Throws<ResourceOperationException>(() => LabReviewContent.Review(row, Read<LabResultChange>("{\"operation\":\"update\",\"reviewStatus\":\"accepted\"}")));
        LabReviewContent.Review(row, Read<LabResultChange>("{\"operation\":\"update\",\"reviewStatus\":\"accepted\",\"reviewReason\":\"Synthetic source conflict reviewed\"}"));
        Assert.Equal("high", row.Flag); Assert.Contains("source_flag_conflict", row.WarningsJson);
        LabReviewContent.Review(row, Read<LabResultChange>("{\"operation\":\"exclude\",\"reviewReason\":\"Synthetic excluded\"}")); Assert.Equal("unknown", row.Flag);
    }
    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, LabHttp.Json)!;
    private static PatchLabReportRequest Patch(string fields) => Read<PatchLabReportRequest>("{\"expectedVersionNumber\":1,\"reason\":\"Synthetic correction\"," + fields + "}");

    [Fact]
    public void ManualContentNeedsNoExtractionServiceAndPreservesZeroNegativeQualitativeAndDatePrecision()
    {
        foreach (var value in new[] { "0", "-0.1", "null", "0.0000000000000000000000000001" })
        {
            var row = new LabResult { Source = "manual" };
            LabReviewContent.Apply(row, Read<LabResultInput>("{\"testName\":\"Synthetic test\",\"rawValue\":\"<0,10 / Negatif\",\"value\":" + value + ",\"comparator\":\"less_than\",\"sourceDate\":\"2026-11-29\",\"dateKind\":\"unknown\"}"), true);
            Assert.Equal("unknown", row.Flag); Assert.Equal("pending_review", row.ReviewStatus); Assert.Equal("[]", row.SourceAnchorsJson);
            Assert.Equal("<0,10 / Negatif", row.RawValue); Assert.Null(row.SourceAt); Assert.Equal(new DateOnly(2026, 11, 29), row.SourceDate);
            Assert.Equal(value == "null" ? null : decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), row.Value);
        }
    }

    [Fact]
    public void PatchOmissionKeepsFieldsNullClearsThemAndEvidenceAndIdentityRemain()
    {
        var report = new LabReport { LabName = "Synthetic lab", CollectedDate = new(2026, 11, 29) };
        var row = new LabResult { LabReportId = report.Id, TestName = "Synthetic", RawValue = "0", Value = 0m, RawUnit = "original-unit", SourceAnchorsJson = "[{\"pageNumber\":1,\"bbox\":[0,0,1,1]}]" };
        var id = row.Id; var rows = new List<LabResult> { row }; var snapshot = LabReviewContent.Snapshot(report, rows);
        LabReviewContent.Patch(report, rows, Patch($"\"labName\":null,\"resultChanges\":[{{\"operation\":\"update\",\"resultId\":\"{id}\",\"value\":null}}]"));
        Assert.Null(report.LabName); Assert.Equal(new DateOnly(2026, 11, 29), report.CollectedDate);
        Assert.Null(row.Value); Assert.Equal("0", row.RawValue); Assert.Equal(id, row.Id); Assert.Equal("original-unit", row.RawUnit);
        Assert.Single(LabResultResponse.From(row).SourceAnchors); Assert.Contains("Synthetic lab", snapshot);
    }

    [Theory]
    [InlineData("0.12345678901234567890123456789")]
    [InlineData("79228162514264337593543950336")]
    [InlineData("1e-29")]
    public void RejectsNumbersThatWouldRoundOrOverflow(string number)
    {
        var input = Read<LabResultInput>($"{{\"testName\":\"Synthetic\",\"dateKind\":\"unknown\",\"value\":{number}}}");
        Assert.Throws<ResourceOperationException>(() => LabReviewContent.Apply(new LabResult(), input, true));
    }

    [Theory]
    [InlineData("{\"sourceDate\":\"2026-11-29\",\"sourceAt\":\"2026-11-29T10:00:00Z\"}")]
    [InlineData("{\"sourceAt\":\"2026-11-29T10:00:00\"}")]
    [InlineData("{\"sourceDate\":\"2026-02-30\"}")]
    [InlineData("{\"dateKind\":null}")]
    public void RejectsAmbiguousInvalidOrConflictingDates(string json) => Assert.Throws<ResourceOperationException>(() => LabReviewContent.Apply(new LabResult(), Read<LabResultInput>(json), false));

    [Fact]
    public void ReviewRequiresExplicitReasonForWarningsAndExclusionAndNeverInventsTrust()
    {
        var row = new LabResult { TestName = "Synthetic", RawValue = "0", Value = 0m, Comparator = "equal", Unit = "mg/L", ReferenceLow = -1, ReferenceHigh = 1, WarningsJson = "[\"missing_reference\"]" };
        Assert.Throws<ResourceOperationException>(() => LabReviewContent.Review(row, Read<LabResultChange>("{\"operation\":\"update\",\"reviewStatus\":\"accepted\"}")));
        LabReviewContent.Review(row, Read<LabResultChange>("{\"operation\":\"update\",\"reviewStatus\":\"accepted\",\"reviewReason\":\"Synthetic reviewed warning\"}"));
        Assert.Equal("unknown", new LabReferenceRules().Compare(row, false).Flag);
        Assert.Throws<ResourceOperationException>(() => LabReviewContent.Review(row, Read<LabResultChange>("{\"operation\":\"exclude\",\"reviewReason\":null}")));
    }

    [Fact]
    public void RejectsDuplicateForeignAndOperationSpecificFieldsAndKeepsExcludedRows()
    {
        var report = new LabReport(); var row = new LabResult { LabReportId = report.Id }; var rows = new List<LabResult> { row };
        foreach (var changes in new[] {
            $"[{{\"operation\":\"exclude\",\"resultId\":\"{row.Id}\",\"reviewReason\":\"Synthetic\",\"unit\":null}}]",
            $"[{{\"operation\":\"update\",\"resultId\":\"{Guid.NewGuid()}\",\"unit\":null}}]",
            $"[{{\"operation\":\"update\",\"resultId\":\"{row.Id}\",\"unit\":null}},{{\"operation\":\"update\",\"resultId\":\"{row.Id}\",\"unit\":null}}]",
            "[{\"operation\":\"add\",\"resultId\":null,\"testName\":\"Synthetic\",\"dateKind\":\"unknown\"}]" })
            Assert.Throws<ResourceOperationException>(() => LabReviewContent.Patch(report, rows, Patch("\"resultChanges\":" + changes)));
        LabReviewContent.Patch(report, rows, Patch($"\"resultChanges\":[{{\"operation\":\"exclude\",\"resultId\":\"{row.Id}\",\"reviewReason\":\"Synthetic duplicate\"}}]"));
        Assert.Single(rows); Assert.Equal("excluded", row.ReviewStatus);
    }

    [Fact]
    public async Task LargeWritesDoNotRelaxSmallBodiesAndNestedDuplicateFieldsAreRejected()
    {
        static HttpRequest Request(string body)
        { var context = new DefaultHttpContext(); context.Request.ContentType = "application/json"; context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body)); return context.Request; }
        var large = JsonSerializer.Serialize(new { expectedVersionNumber = 1, summary = new string('a', 5000) });
        await Assert.ThrowsAsync<ResourceOperationException>(() => LabHttp.Body<CreateLabInsightRequest>(Request(large), default));
        Assert.Equal(5000, (await LabHttp.Body<CreateLabInsightRequest>(Request(large), default, LabHttp.MaxJson)).Summary!.Length);
        await Assert.ThrowsAsync<ResourceOperationException>(() => LabHttp.Body<PatchLabReportRequest>(Request("{\"expectedVersionNumber\":1,\"reason\":\"Synthetic\",\"resultChanges\":[{\"operation\":\"add\",\"testName\":\"A\",\"testName\":\"B\"}]}"), default, LabHttp.MaxJson));
        await Assert.ThrowsAsync<ResourceOperationException>(() => LabHttp.Body<CreateLabInsightRequest>(Request(new string(' ', LabHttp.MaxJson + 1)), default, LabHttp.MaxJson));
    }

    [Fact]
    public void UnicodeLimitCountsCodePointsInsteadOfUtf16Units()
    {
        var text = string.Concat(Enumerable.Repeat("🧪", 8000)); Assert.Equal(text, LabReviewContent.Required(text, 8000));
        Assert.Throws<ResourceOperationException>(() => LabReviewContent.Required(text + "a", 8000));
        Assert.Throws<ResourceOperationException>(() => LabReviewContent.Required("Synthetic\0note", 8000));
    }
}
