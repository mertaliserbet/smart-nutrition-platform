using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartNutrition.Api.Features.LabReports;
using static SmartNutrition.Api.Tests.GeminiLabExtractionTests;

namespace SmartNutrition.Api.Tests;

public sealed partial class LabReportApiTests
{
    private static Task<RegistrationApiFactory> GeminiHost(HttpMessageHandler handler, int userQuota = 10, int appQuota = 100) =>
        AnalysisHost(null, configure: services =>
        {
            services.PostConfigure<LabAnalysisOptions>(o => o.Enabled = false);
            services.PostConfigure<LabGeminiOptions>(o =>
            {
                o.Enabled = true; o.ApiKey = "synthetic-provider-test-key"; o.RetryDelayMilliseconds = 1;
                o.UserJobsPerDay = userQuota; o.ApplicationJobsPerDay = appQuota;
            });
            services.AddHttpClient<GeminiLabExtractionClient>().ConfigurePrimaryHttpMessageHandler(() => handler);
        });

    private static async Task<LabReportSummaryResponse> UploadGeminiFixture(HttpClient owner)
    {
        using var form = Form(Fixture(), "fictional.pdf");
        using var response = await owner.PostAsync(Root, form); await Status(response, 201);
        return (await response.Content.ReadFromJsonAsync<LabReportSummaryResponse>())!;
    }

    [PostgresFact]
    public async Task GeminiDraftNeedsExplicitReviewPreservesWrongUnitEvidenceAndKeepsMobileMetadataClean()
    {
        var calls = 0; var handler = new Reply((_, _) => { calls++; return Task.FromResult(Ok(Envelope(Output("pg/L")))); });
        await using var f = await GeminiHost(handler); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var report = await UploadGeminiFixture(owner); await Authorize(f, p, owner, report);
        var requests = await Task.WhenAll(Start(expert, report.Id, 1), Start(expert, report.Id, 1)); Assert.Equal(requests[0].Id, requests[1].Id);
        Assert.Equal(0, calls); Assert.True(await Process(f)); Assert.Equal(1, calls);
        await using var db = f.Database(); var job = await db.LabProcessingJobs.SingleAsync();
        Assert.Equal("succeeded", job.Status); Assert.Equal("gemini-3.5-flash-lite", job.ModelVersion);
        var row = await db.LabResults.SingleAsync(); Assert.Equal("pg/L", row.RawUnit); Assert.Equal("pending_review", row.ReviewStatus);
        Assert.Null(row.TestCode); Assert.Equal("unknown", row.Flag);
        using var unreviewed = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = 2 }); await Status(unreviewed, 422);
        using var noReason = await expert.PatchAsJsonAsync($"{Root}/{report.Id}", new { expectedVersionNumber = 2, reason = "Synthetic review",
            resultChanges = new[] { new { operation = "update", resultId = row.Id, reviewStatus = "accepted" } } }); await Status(noReason, 422);
        await Correct(expert, report.Id, 2, [new { operation = "update", resultId = row.Id, unit = "ng/L", reviewStatus = "accepted", reviewReason = "Checked original fictional document; corrected pg/L to ng/L." }]);
        using var verified = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = 3 }); await Status(verified, 201);
        db.ChangeTracker.Clear(); Assert.Contains("pg/L", (await db.LabProcessingJobs.SingleAsync()).ExtractionJson);
        var old = await db.LabReportVersions.SingleAsync(x => x.VersionNumber == 2); Assert.Contains("pg/L", old.SnapshotJson);
        using var metadata = await owner.GetAsync($"{Root}/{report.Id}"); await Status(metadata, 200);
        var summary = await metadata.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("succeeded", summary.GetProperty("processingStatus").GetString());
        foreach (var secret in new[] { "rawValue", "results", "insights", "extractionJson", "apiKey", "warnings" }) Assert.False(summary.TryGetProperty(secret, out _));
        Assert.DoesNotContain("Sentetik B12", summary.GetRawText());
        using var denied = await owner.GetAsync($"{Root}/{report.Id}/results?page=1&pageSize=10&versionNumber=3"); await Status(denied, 403);
        Assert.DoesNotContain("Sentetik B12", f.Logs); Assert.DoesNotContain("synthetic-provider-test-key", f.Logs);
    }

    [PostgresFact]
    public async Task GeminiQuotasReserveAtomicallyDuplicateStartsDoNotChargeAndUnlistedFilesNeverQueue()
    {
        var calls = 0; var handler = new Reply((_, _) => { calls++; return Task.FromResult(Ok(Envelope(Output()))); });
        await using var f = await GeminiHost(handler, userQuota: 1, appQuota: 2); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var unlisted = await Upload(owner); await Authorize(f, p, owner, unlisted);
        using var blocked = await expert.PostAsJsonAsync($"{Root}/{unlisted.Id}/analyses", new { expectedVersionNumber = 1 }); await Status(blocked, 422);
        var first = await UploadGeminiFixture(owner); await Scan(f, first.Document!.Id);
        using var firstShare = await Share(owner, first.Id, p.Relationship.Id, true); await Status(firstShare, 200);
        var job = await Start(expert, first.Id, 1);
        Assert.Equal(job.Id, (await Start(expert, first.Id, 1)).Id);
        var second = await UploadGeminiFixture(owner); await Scan(f, second.Document!.Id);
        using var secondShare = await Share(owner, second.Id, p.Relationship.Id, true); await Status(secondShare, 200);
        using var limited = await expert.PostAsJsonAsync($"{Root}/{second.Id}/analyses", new { expectedVersionNumber = 1 }); await Status(limited, 429);
        await using var db = f.Database(); Assert.Single(await db.LabProcessingJobs.ToArrayAsync()); Assert.Equal(0, calls);
        await Process(f); Assert.Equal(1, calls);
    }

    [PostgresFact]
    public async Task GeminiApplicationQuotaSerializesConcurrentDifferentUsers()
    {
        await using var f = await GeminiHost(new Reply((_, _) => Task.FromResult(Ok(Envelope(Output())))), appQuota: 1);
        var a = await Seed(f); var b = await Seed(f);
        using var ownerA = Bearer(f, a.Owner, "client"); using var ownerB = Bearer(f, b.Owner, "client");
        using var expertA = Bearer(f, a.Expert, "dietitian"); using var expertB = Bearer(f, b.Expert, "dietitian");
        var reportA = await UploadGeminiFixture(ownerA); var reportB = await UploadGeminiFixture(ownerB);
        await Authorize(f, a, ownerA, reportA); await Authorize(f, b, ownerB, reportB);
        var replies = await Task.WhenAll(expertA.PostAsJsonAsync($"{Root}/{reportA.Id}/analyses", new { expectedVersionNumber = 1 }),
            expertB.PostAsJsonAsync($"{Root}/{reportB.Id}/analyses", new { expectedVersionNumber = 1 }));
        try { Assert.Equal(new[] { 202, 429 }, replies.Select(x => (int)x.StatusCode).Order().ToArray()); }
        finally { foreach (var response in replies) response.Dispose(); }
        await using var db = f.Database(); Assert.Single(await db.LabProcessingJobs.ToArrayAsync());
    }

    [PostgresFact]
    public async Task GeminiLateResponsesCannotSurviveRevocationRelationshipEndOrVersionRace()
    {
        foreach (var action in new[] { "share", "consent", "category", "relationship", "version", "expert" })
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new Reply(async (_, _) => { entered.TrySetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(30)); return Ok(Envelope(Output())); });
            await using var f = await GeminiHost(handler); var p = await Seed(f);
            using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
            var report = await UploadGeminiFixture(owner); await Authorize(f, p, owner, report); await Start(expert, report.Id, 1);
            var work = Process(f); await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            try
            {
                await using var db = f.Database();
                if (action == "share") { using var response = await Share(owner, report.Id, p.Relationship.Id, false); await Status(response, 200); }
                else if (action == "consent") { var consent = await db.ConsentRecords.SingleAsync(); using var response = await owner.PostAsync($"/api/v1/consent-records/{consent.Id}/withdraw", null); await Status(response, 204); }
                else if (action == "category") { var permission = await db.DataSharingPermissions.SingleAsync(); using var response = await owner.PatchAsJsonAsync($"{Permissions}/{permission.Id}", new { isGranted = false, consentRecordId = permission.ConsentRecordId }); await Status(response, 200); }
                else if (action == "relationship") { using var response = await owner.PostAsync($"/api/v1/dietitian-relationships/{p.Relationship.Id}/end", null); await Status(response, 200); }
                else if (action == "expert") await db.DietitianProfiles.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsVerified, false));
                else await db.LabReports.ExecuteUpdateAsync(s => s.SetProperty(x => x.VersionNumber, 2).SetProperty(x => x.LabName, "Synthetic expert correction"));
            }
            finally { release.TrySetResult(); }
            await work.WaitAsync(TimeSpan.FromSeconds(15));
            await using var final = f.Database(); var job = await final.LabProcessingJobs.SingleAsync();
            Assert.Equal(action == "version" ? "failed" : "cancelled", job.Status);
            Assert.Empty(await final.LabResults.ToArrayAsync()); Assert.Single(await final.LabReportVersions.ToArrayAsync());
        }
    }

    [PostgresFact]
    public async Task GeminiExpiredUnknownOutcomeIsNotSentAgain()
    {
        var calls = 0; var handler = new Reply((_, _) => { calls++; return Task.FromResult(Ok(Envelope(Output()))); });
        await using var f = await GeminiHost(handler); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var report = await UploadGeminiFixture(owner); await Authorize(f, p, owner, report); await Start(expert, report.Id, 1);
        await using var db = f.Database();
        var expired = DateTimeOffset.UtcNow.AddMinutes(-10);
        await db.LabProcessingJobs.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "processing").SetProperty(x => x.AttemptCount, 1)
            .SetProperty(x => x.CreatedAt, expired).SetProperty(x => x.StartedAt, expired));
        await Process(f); var job = await db.LabProcessingJobs.SingleAsync(); Assert.Equal("failed", job.Status);
        Assert.Equal("processing_timeout", job.ErrorCode); Assert.Equal(0, calls);
    }
}
