using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartNutrition.Api.Features.LabReports;

namespace SmartNutrition.Api.Tests;

public sealed partial class LabReportApiTests
{
    [RealLabOcrFact]
    [Trait("Category", "RealLabOCR")]
    public async Task RealU10TextRasterAndMixedDocumentsBecomeDraftsWithLosslessEvidenceAndHistory()
    {
        var address = Environment.GetEnvironmentVariable("SMART_NUTRITION_TEST_LAB_OCR_ADDRESS")!;
        var key = (await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("SMART_NUTRITION_TEST_LAB_OCR_KEY_FILE")!)).Trim();
        var fixtures = Environment.GetEnvironmentVariable("SMART_NUTRITION_TEST_LAB_OCR_FIXTURES")!;
        await using var f = await AnalysisHost(null, worker: true, configure: services =>
        {
            services.PostConfigure<LabAnalysisOptions>(o => { o.ServiceAddress = address; o.ServiceKey = key; });
            if (int.TryParse(Environment.GetEnvironmentVariable(LocalClamAvFactAttribute.PortVariable), out _))
                services.AddSingleton<ILabDocumentScanner>(ClamAvScannerTests.LocalScanner());
        });
        var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var consent = await Consent(owner, p.Relationship.Id);
        using var grant = await Grant(owner, p.Relationship.Id, consent.Id); await Status(grant, 201);
        foreach (var (name, count) in new[] { ("text_only_pdf.pdf", 1), ("png.png", 5), ("mixed_pdf.pdf", 6), ("clinical_scan.pdf", 10) })
        {
            using var form = Form(await File.ReadAllBytesAsync(Path.Combine(fixtures, name)), name);
            using var uploaded = await owner.PostAsync(Root, form); await Status(uploaded, 201);
            var report = (await uploaded.Content.ReadFromJsonAsync<LabReportSummaryResponse>())!;
            await Scan(f, report.Document!.Id);
            using var share = await Share(owner, report.Id, p.Relationship.Id, true); await Status(share, 200);
            var started = await Start(expert, report.Id, 1);
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            LabProcessingResponse? current;
            do
            {
                await Task.Delay(200, deadline.Token);
                current = await expert.GetFromJsonAsync<LabProcessingResponse>($"{Root}/{report.Id}/analyses/{started.Id}", deadline.Token);
            } while (current!.Status is "queued" or "processing");
            Assert.True(current.Status == "succeeded", $"{name}: {current.Status}/{current.ErrorCode}");
            await using var db = f.Database();
            var job = await db.LabProcessingJobs.SingleAsync(x => x.Id == started.Id);
            var rows = await db.LabResults.Where(x => x.LabReportId == report.Id).OrderBy(x => x.Position).ToArrayAsync();
            Assert.Equal(count, rows.Length); Assert.All(rows, row => { Assert.Equal("pending_review", row.ReviewStatus); Assert.Equal("unknown", row.Flag); Assert.NotEqual("[]", row.SourceAnchorsJson); });
            Assert.NotNull(job.ParserVersion); Assert.StartsWith("paddleocr/", job.OcrVersion); Assert.NotNull(job.ModelVersion);
            using var evidence = JsonDocument.Parse(job.ExtractionJson!);
            for (var i = 0; i < rows.Length; i++)
            {
                var source = evidence.RootElement.GetProperty("results")[i];
                Assert.Equal(rows[i].RawValue, source.GetProperty("rawValue").GetString());
                Assert.Equal(rows[i].Value, LabExtractionValidator.Decimal(source.GetProperty("value")));
                Assert.Equal(JsonSerializer.Serialize(source.GetProperty("sourceAnchors")), JsonSerializer.Serialize(JsonDocument.Parse(rows[i].SourceAnchorsJson).RootElement));
            }
            if (name == "text_only_pdf.pdf") Assert.All(rows, r => Assert.Equal("pdf_text", r.Source));
            if (name == "png.png") Assert.All(rows, r => Assert.Equal("ocr", r.Source));
            if (name == "clinical_scan.pdf")
            {
                Assert.All(rows, r => Assert.Equal("ocr", r.Source));
                var ferritin = Assert.Single(rows, r => r.TestName == "Ferritin Serum");
                Assert.Equal(21.75m, ferritin.Value); Assert.Equal("21,75", ferritin.RawValue);
                Assert.Equal(10m, ferritin.ReferenceLow); Assert.Equal(80m, ferritin.ReferenceHigh);
                Assert.Null(ferritin.TestCode); Assert.Null(ferritin.Unit);
                Assert.Contains(rows, r => r.RawValue == "2,670" && r.Value == null);
            }
            if (name == "mixed_pdf.pdf") { Assert.Contains(rows, r => r.Source == "pdf_text"); Assert.Contains(rows, r => r.Source == "ocr"); }
            var version = await db.LabReportVersions.SingleAsync(x => x.LabReportId == report.Id && x.VersionNumber == 2);
            using var results = await expert.GetAsync($"{Root}/{report.Id}/results?page=1&pageSize=100&versionNumber=2"); await Status(results, 200);
            Assert.Equal(count, (await results.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalCount").GetInt32());
            using var history = await expert.GetAsync($"{Root}/{report.Id}/versions/{version.Id}"); await Status(history, 200);
            Assert.Equal(count, (await history.Content.ReadFromJsonAsync<LabReportVersionResponse>())!.Snapshot.Results.Length);
            await Correct(expert, report.Id, 2, rows.Select(row => string.IsNullOrWhiteSpace(row.TestName) || string.IsNullOrWhiteSpace(row.RawValue)
                ? (object)new { operation = "exclude", resultId = row.Id, reviewReason = "Synthetic incomplete extracted row excluded" }
                : new { operation = "update", resultId = row.Id, reviewStatus = "accepted", reviewReason = "Synthetic original fields and warnings reviewed" }).ToArray());
            using var proof = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = 3 }); await Status(proof, 201);
            using var note = await expert.PostAsJsonAsync($"{Root}/{report.Id}/insights", new { expectedVersionNumber = 3, summary = "Synthetic local OCR review note" }); await Status(note, 201);
            using var notes = await expert.GetAsync($"{Root}/{report.Id}/insights?page=1&pageSize=10&versionNumber=3"); await Status(notes, 200);
            Assert.Equal(2, (await notes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalCount").GetInt32());
        }
        using var withdrawn = await owner.PostAsync($"/api/v1/consent-records/{consent.Id}/withdraw", null); await Status(withdrawn, 204);
        using var denied = await expert.GetAsync($"/api/v1/dietitian/clients/{p.Client.Id}/lab-reports?page=1&pageSize=10"); await Status(denied, 403);
        Assert.DoesNotContain("Sayı biçimi", f.Logs); Assert.DoesNotContain("rawCells", f.Logs); Assert.DoesNotContain(key, f.Logs);
    }
}

public sealed class RealLabOcrFactAttribute : FactAttribute
{
    public RealLabOcrFactAttribute()
    {
        if (new[] { PostgresFactAttribute.ConnectionVariable, "SMART_NUTRITION_TEST_LAB_OCR_ADDRESS", "SMART_NUTRITION_TEST_LAB_OCR_KEY_FILE", "SMART_NUTRITION_TEST_LAB_OCR_FIXTURES" }
            .Any(x => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(x))))
            Skip = "Set the dedicated synthetic PostgreSQL, private U10 service and synthetic fixture variables for real OCR integration.";
    }
}
