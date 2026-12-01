using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SmartNutrition.Api.Features.LabReports;

namespace SmartNutrition.Api.Tests;

// Opt-in: one real provider call over a reviewed synthetic fixture, through the real API
// pipeline (upload, consent/share, persistent job, draft version, review, verification, note)
// on an isolated test database. Needs SMART_NUTRITION_TEST_LAB_GEMINI_LIVE=1, the test DB
// variable and LabReports:Gemini:ApiKey in the API user secrets. Never runs by default.
public sealed class LabGeminiLiveFactAttribute : FactAttribute
{
    public LabGeminiLiveFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SMART_NUTRITION_TEST_LAB_GEMINI_LIVE") != "1" ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.ConnectionVariable)))
            Skip = "Set SMART_NUTRITION_TEST_LAB_GEMINI_LIVE=1 and the isolated test DB to run the live synthetic Gemini flow.";
    }
}

public sealed partial class LabReportApiTests
{
    [LabGeminiLiveFact]
    public async Task LiveGeminiSyntheticDocumentFollowsTheExistingReviewFlow()
    {
        var key = new ConfigurationBuilder().AddUserSecrets(typeof(GeminiLabExtractionClient).Assembly, optional: true).Build()["LabReports:Gemini:ApiKey"];
        Assert.False(string.IsNullOrWhiteSpace(key), "LabReports:Gemini:ApiKey user secret is missing.");
        await using var f = await AnalysisHost(null, configure: services =>
        {
            services.PostConfigure<LabAnalysisOptions>(o => o.Enabled = false);
            services.PostConfigure<LabGeminiOptions>(o => { o.Enabled = true; o.ApiKey = key!; });
        });
        var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "LabFixtures", "layouts", "dev-04-mixed-irrelevant-middle.pdf"));
        using var form = Form(bytes, "synthetic-mixed.pdf");
        using var uploaded = await owner.PostAsync(Root, form); await Status(uploaded, 201);
        var report = (await uploaded.Content.ReadFromJsonAsync<LabReportSummaryResponse>())!;
        await Authorize(f, p, owner, report);

        // Double click: both starts return the same durable job and no provider call happens yet.
        var starts = await Task.WhenAll(Start(expert, report.Id, 1), Start(expert, report.Id, 1));
        Assert.Equal(starts[0].Id, starts[1].Id);
        Assert.True(await Process(f));
        await using var db = f.Database();
        var job = await db.LabProcessingJobs.SingleAsync();
        Assert.Equal("succeeded", job.Status); Assert.Equal(1, job.AttemptCount); Assert.Equal(LabGeminiOutput.Version, job.ParserVersion);
        Assert.False(await Process(f)); // nothing left to send again

        using var current = await expert.GetAsync($"{Root}/{report.Id}"); await Status(current, 200);
        var version = (await current.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("versionNumber").GetInt32();
        Assert.Equal(2, version);
        using var listed = await expert.GetAsync($"{Root}/{report.Id}/results?page=1&pageSize=50&versionNumber={version}"); await Status(listed, 200);
        var rows = (await listed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").Deserialize<LabResultResponse[]>(LabHttp.Json)!;
        Assert.NotEmpty(rows);
        Assert.All(rows, r =>
        {
            Assert.Equal("pending_review", r.ReviewStatus); Assert.Equal("unknown", r.Flag); Assert.Null(r.TestCode); Assert.Equal("ocr", r.Source);
            Assert.Contains("external_extraction_unverified", r.Warnings); Assert.Contains("pages_without_rows", r.Warnings);
            Assert.All(r.SourceAnchors, a => Assert.Equal([0m, 0m, 1m, 1m], a.Bbox));
        });

        // Expert compares with the source: accept the first row, exclude the rest with reasons.
        var changes = rows.Select((r, i) => i == 0
            ? (object)new { operation = "update", resultId = r.Id, reviewStatus = "accepted", reviewReason = "Synthetic: compared with source page." }
            : new { operation = "update", resultId = r.Id, reviewStatus = "excluded", reviewReason = "Synthetic: excluded during demo review." }).ToArray();
        using var unreviewed = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = version }); await Status(unreviewed, 422);
        var corrected = await Correct(expert, report.Id, version, changes);
        using var verified = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = corrected.VersionNumber }); await Status(verified, 201);
        using var note = await expert.PostAsJsonAsync($"{Root}/{report.Id}/insights", new { expectedVersionNumber = corrected.VersionNumber, summary = "Synthetic live review note" }); await Status(note, 201);

        // Client metadata stays free of results; the client cannot read the expert result view.
        using var metadata = await owner.GetAsync($"{Root}/{report.Id}"); await Status(metadata, 200);
        var summary = await metadata.Content.ReadFromJsonAsync<JsonElement>();
        foreach (var hidden in new[] { "results", "warnings", "extractionJson", "insights" }) Assert.False(summary.TryGetProperty(hidden, out _));
        using var denied = await owner.GetAsync($"{Root}/{report.Id}/results?page=1&pageSize=10&versionNumber={corrected.VersionNumber}"); await Status(denied, 403);
        Assert.DoesNotContain(key!, f.Logs); Assert.DoesNotContain(rows[0].TestName ?? "\u0000", f.Logs);

        if (Environment.GetEnvironmentVariable("SMART_NUTRITION_TEST_LAB_GEMINI_EVIDENCE") is { Length: > 0 } evidence)
        {
            using var metrics = JsonDocument.Parse(job.ExtractionJson!);
            File.WriteAllText(evidence, JsonSerializer.Serialize(new
            {
                fixture = "dev-04-mixed-irrelevant-middle.pdf", jobStatus = job.Status, job.AttemptCount, job.ParserVersion, job.ModelVersion,
                duplicateStartsReturnedSameJob = true, draftVersion = version, rows = rows.Select(r => new { r.TestName, r.RawValue, r.RawUnit, r.RawReference,
                    page = r.SourceAnchors.Select(a => a.PageNumber).FirstOrDefault(), r.ReviewStatus, r.Warnings }),
                verifiedVersion = corrected.VersionNumber, noteCreated = true, clientResultsStatus = 403,
                providerMetrics = metrics.RootElement.GetProperty("metrics").Clone()
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
