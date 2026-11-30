using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;
using SmartNutrition.Api.Features.LabReports;

namespace SmartNutrition.Api.Tests;

public sealed partial class LabReportApiTests
{
    private static Task<RegistrationApiFactory> AnalysisHost(ILabExtractionClient? fake, bool web = false, bool worker = false, Action<IServiceCollection>? configure = null) => Host(new TestScanner(), services: s =>
    {
        s.PostConfigure<LabAnalysisOptions>(o => { o.Enabled = true; o.ServiceAddress = "http://127.0.0.1:8097"; o.ServiceKey = new string('a', 64); });
        if (fake is not null) { s.RemoveAll<ILabExtractionClient>(); s.AddSingleton(fake); }
        if (!worker)
            foreach (var descriptor in s.Where(x => x.ServiceType == typeof(IHostedService) && x.ImplementationType == typeof(LabAnalysisWorker)).ToArray()) s.Remove(descriptor);
        configure?.Invoke(s);
    }, web: web);

    private static async Task<LabProcessingResponse> Start(HttpClient expert, Guid report, int version)
    {
        using var response = await expert.PostAsJsonAsync($"{Root}/{report}/analyses", new { expectedVersionNumber = version });
        await Status(response, 202); var job = (await response.Content.ReadFromJsonAsync<LabProcessingResponse>())!;
        Assert.Equal($"{Root}/{report}/analyses/{job.Id}", response.Headers.Location!.ToString()); return job;
    }
    private static async Task<bool> Process(RegistrationApiFactory factory)
    { await using var scope = factory.Services.CreateAsyncScope(); return await scope.ServiceProvider.GetRequiredService<LabAnalysisProcessor>().ProcessNextAsync(default); }

    [PostgresFact]
    public async Task AnalysisPersistsBefore202DeduplicatesConcurrentStartsAndCreatesAtomicDraftHistory()
    {
        var fake = new ExtractionFake(); await using var f = await AnalysisHost(fake);
        var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var report = await Upload(owner); await Authorize(f, p, owner, report);
        var starts = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Start(expert, report.Id, 1)));
        Assert.Single(starts.Select(x => x.Id).Distinct());
        await using var db = f.Database(); var queued = await db.LabProcessingJobs.SingleAsync();
        Assert.Equal("queued", queued.Status); Assert.Equal(0, queued.AttemptCount); Assert.Empty(await db.LabResults.ToListAsync());
        Assert.Equal(p.Expert.Id, queued.RequestedByUserId); Assert.Equal(p.Relationship.Id, queued.RelationshipId);
        Assert.Equal((await db.LabReportDocuments.SingleAsync()).Sha256, queued.DocumentSha256);
        var original = (await db.LabReportVersions.SingleAsync()).SnapshotJson;
        Assert.True(await Process(f)); Assert.False(await Process(f)); db.ChangeTracker.Clear();
        var job = await db.LabProcessingJobs.SingleAsync(); Assert.Equal("succeeded", job.Status); Assert.Equal(1, job.AttemptCount);
        var row = await db.LabResults.SingleAsync(); Assert.Equal("pending_review", row.ReviewStatus); Assert.Equal("unknown", row.Flag);
        Assert.Equal(0.00125m, row.Value); Assert.Contains("Synthetic raw evidence", job.ExtractionJson);
        Assert.Equal(original, (await db.LabReportVersions.SingleAsync(x => x.VersionNumber == 1)).SnapshotJson);
        using var results = await expert.GetAsync($"{Root}/{report.Id}/results?page=1&pageSize=1&versionNumber=2"); await Status(results, 200);
        var resultJson = await results.Content.ReadFromJsonAsync<JsonElement>(); Assert.Equal(1, resultJson.GetProperty("totalCount").GetInt32());
        Assert.Equal(JsonValueKind.Number, resultJson.GetProperty("items")[0].GetProperty("value").ValueKind);
        Assert.False(resultJson.GetProperty("items")[0].TryGetProperty("position", out _));
        using var oldPage = await expert.GetAsync($"{Root}/{report.Id}/results?page=1&pageSize=1&versionNumber=1"); await Status(oldPage, 409);
        using var versions = await expert.GetAsync($"{Root}/{report.Id}/versions?page=1&pageSize=10"); await Status(versions, 200);
        Assert.Equal(2, (await versions.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items")[0].GetProperty("versionNumber").GetInt32());
        var currentVersion = await db.LabReportVersions.SingleAsync(x => x.VersionNumber == 2);
        using var snapshot = await expert.GetAsync($"{Root}/{report.Id}/versions/{currentVersion.Id}"); await Status(snapshot, 200);
        Assert.Single((await snapshot.Content.ReadFromJsonAsync<LabReportVersionResponse>())!.Snapshot.Results);
        var consent = await db.ConsentRecords.SingleAsync();
        db.LabReportVerifications.Add(new LabReportVerification { LabReportVersionId = currentVersion.Id, VerifiedByUserId = p.Expert.Id,
            DietitianId = p.Dietitian.Id, RelationshipId = p.Relationship.Id, ConsentRecordId = consent.Id, CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var metadata = await owner.GetFromJsonAsync<LabReportSummaryResponse>($"{Root}/{report.Id}"); Assert.Equal("verified", metadata!.VerificationStatus); Assert.Equal("succeeded", metadata.ProcessingStatus);
        var immutable = currentVersion.SnapshotJson;
        await Start(expert, report.Id, 2); await Process(f); db.ChangeTracker.Clear();
        Assert.Equal(immutable, (await db.LabReportVersions.SingleAsync(x => x.Id == currentVersion.Id)).SnapshotJson);
        Assert.Equal("pending_review", (await db.LabResults.SingleAsync()).ReviewStatus);
        metadata = await owner.GetFromJsonAsync<LabReportSummaryResponse>($"{Root}/{report.Id}"); Assert.Equal("stale", metadata!.VerificationStatus);
        Assert.DoesNotContain("Synthetic raw evidence", f.Logs); Assert.DoesNotContain("1.25e-3", f.Logs);
        Assert.DoesNotContain("extractionJson", JsonSerializer.Serialize(metadata));
    }

    [PostgresFact]
    public async Task ExpertOnlyRoutesKeepUuidPermissionAndTransportIsolation()
    {
        await using var f = await AnalysisHost(new ExtractionFake(), web: true); var p = await Seed(f); var other = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian"); using var foreign = Bearer(f, other.Expert, "dietitian");
        var report = await Upload(owner);
        using var unclean = await expert.PostAsJsonAsync($"{Root}/{report.Id}/analyses", new { expectedVersionNumber = 1 }); await Status(unclean, 403);
        await Authorize(f, p, owner, report); var job = await Start(expert, report.Id, 1);
        foreach (var path in new[] { $"{Root}/{report.Id}/results?page=1&pageSize=10&versionNumber=1", $"{Root}/{report.Id}/analyses/{job.Id}",
            $"{Root}/{report.Id}/versions?page=1&pageSize=10", $"{Root}/{report.Id}/versions/{Guid.NewGuid()}" })
        {
            using var denied = await owner.GetAsync(path); await Status(denied, 403);
            using var wrong = await foreign.GetAsync(path); await Status(wrong, 404);
        }
        using var wrongJob = await expert.GetAsync($"{Root}/{report.Id}/analyses/{Guid.NewGuid()}"); await Status(wrongJob, 404);
        using var wrongVersion = await expert.PostAsJsonAsync($"{Root}/{report.Id}/analyses", new { expectedVersionNumber = 2 }); await Status(wrongVersion, 409);
        using var badBody = await expert.PostAsJsonAsync($"{Root}/{report.Id}/analyses", new { expectedVersionNumber = 1, url = "https://example.test" }); await Status(badBody, 400);
        using var invalid = await expert.PostAsJsonAsync($"{Root}/{report.Id}/analyses", new { expectedVersionNumber = 0 }); await Status(invalid, 422);
        foreach (var query in new[] { "page=1&pageSize=101", "page=1&pageSize=10&page=2", "page=1&pageSize=10&versionNumber=1&extra=true" })
        { using var badQuery = await expert.GetAsync($"{Root}/{report.Id}/results?{query}"); await Status(badQuery, 400); }
        using var mixed = new HttpRequestMessage(HttpMethod.Get, $"{Root}/{report.Id}/analyses/{job.Id}"); mixed.Headers.Add("Cookie", "__Host-smart-nutrition-session=synthetic");
        using var mixedResponse = await expert.SendAsync(mixed); await Status(mixedResponse, 400);
        using var web = f.Client(); await Login(web, p.Expert.Email);
        using var noOrigin = await web.PostAsJsonAsync($"{Root}/{report.Id}/analyses", new { expectedVersionNumber = 1 }); await Status(noOrigin, 403);
        using var csrfRequest = new HttpRequestMessage(HttpMethod.Post, $"{Root}/{report.Id}/analyses") { Content = JsonContent.Create(new { expectedVersionNumber = 1 }) };
        csrfRequest.Headers.Add("Origin", "https://localhost"); using var noCsrf = await web.SendAsync(csrfRequest); await Status(noCsrf, 400);
        var csrf = await web.GetFromJsonAsync<JsonElement>("/api/v1/auth/csrf");
        using var validRequest = new HttpRequestMessage(HttpMethod.Post, $"{Root}/{report.Id}/analyses") { Content = JsonContent.Create(new { expectedVersionNumber = 1 }) };
        validRequest.Headers.Add("Origin", "https://localhost"); validRequest.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("requestToken").GetString());
        using var valid = await web.SendAsync(validRequest); await Status(valid, 202);
        Assert.Equal(job.Id, (await valid.Content.ReadFromJsonAsync<LabProcessingResponse>())!.Id);
    }

    [PostgresFact]
    public async Task RevocationEndAndDeletionCancelDurablyAndIgnoreLateResponsesEvenAfterRegrant()
    {
        foreach (var action in new[] { "share", "category", "consent", "relationship", "delete" })
        {
            var fake = new ExtractionFake { Pause = true }; await using var f = await AnalysisHost(fake);
            var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
            var report = await Upload(owner); await Authorize(f, p, owner, report); await Start(expert, report.Id, 1);
            var work = Process(f); await fake.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await using var db = f.Database();
            if (action == "share")
            {
                using var off = await Share(owner, report.Id, p.Relationship.Id, false); await Status(off, 200);
                using var on = await Share(owner, report.Id, p.Relationship.Id, true); await Status(on, 200);
            }
            else if (action == "category")
            {
                var permission = await db.DataSharingPermissions.SingleAsync();
                using var off = await owner.PatchAsJsonAsync($"{Permissions}/{permission.Id}", new { isGranted = false, consentRecordId = permission.ConsentRecordId }); await Status(off, 200);
            }
            else if (action == "consent")
            { var consent = await db.ConsentRecords.SingleAsync(); using var off = await owner.PostAsync($"/api/v1/consent-records/{consent.Id}/withdraw", null); await Status(off, 204); }
            else if (action == "relationship")
            { using var off = await owner.PostAsync($"/api/v1/dietitian-relationships/{p.Relationship.Id}/end", null); await Status(off, 200); }
            else { using var deleted = await owner.DeleteAsync($"{Root}/{report.Id}"); await Status(deleted, 204); }
            Assert.Equal("cancelled", (await db.LabProcessingJobs.AsNoTracking().SingleAsync()).Status);
            if (action == "delete")
            { await using var scope = f.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<LabDocumentMaintenance>().PurgeAsync(report.Document!.Id, default); }
            fake.Release.TrySetResult(); await work;
            Assert.Empty(await db.LabResults.ToArrayAsync());
            if (action == "delete") { Assert.Empty(await db.LabProcessingJobs.ToArrayAsync()); Assert.Empty(await db.LabReportVersions.ToArrayAsync()); }
            else { Assert.Equal("cancelled", (await db.LabProcessingJobs.AsNoTracking().SingleAsync()).Status); Assert.Single(await db.LabReportVersions.ToArrayAsync()); }
        }
    }

    [PostgresFact]
    public async Task ExpiredAttemptIsRecoveredWithFenceAndDuplicateCompletionCannotCreateAnotherVersion()
    {
        await using var f = await AnalysisHost(new ExtractionFake()); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var report = await Upload(owner); await Authorize(f, p, owner, report); var job = await Start(expert, report.Id, 1);
        await using var db = f.Database(); var old = DateTimeOffset.UtcNow.AddMinutes(-10);
        await db.LabProcessingJobs.Where(x => x.Id == job.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, old).SetProperty(x => x.StartedAt, old)
            .SetProperty(x => x.Status, "processing").SetProperty(x => x.AttemptCount, 1));
        Assert.True(await Process(f));
        Assert.Equal(2, (await db.LabProcessingJobs.SingleAsync()).AttemptCount);
        var doc = await db.LabReportDocuments.SingleAsync(); var evidence = LabAnalysisTests.EvidenceFor(doc);
        var result = LabAnalysisTests.Extract(evidence, doc);
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var processor = scope.ServiceProvider.GetRequiredService<LabAnalysisProcessor>();
            await processor.CompleteAsync(job.Id, 1, result, null, default);
            await processor.CompleteAsync(job.Id, 2, result, null, default);
        }
        Assert.Equal(2, await db.LabReportVersions.CountAsync()); Assert.Single(await db.LabResults.ToListAsync());
    }

    [PostgresFact]
    public async Task StaleVersionAndHashFailWithoutOverwritingExpertContent()
    {
        foreach (var mutateHash in new[] { false, true })
        {
            var fake = new ExtractionFake { Pause = true }; await using var f = await AnalysisHost(fake); var p = await Seed(f);
            using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
            var report = await Upload(owner); await Authorize(f, p, owner, report); await Start(expert, report.Id, 1);
            var work = Process(f); await fake.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await using var db = f.Database();
            if (mutateHash) await db.LabReportDocuments.ExecuteUpdateAsync(s => s.SetProperty(x => x.Sha256, new string('a', 64)));
            else await db.LabReports.ExecuteUpdateAsync(s => s.SetProperty(x => x.VersionNumber, 2).SetProperty(x => x.LabName, "Synthetic expert correction"));
            fake.Release.TrySetResult(); await work;
            var job = await db.LabProcessingJobs.SingleAsync(); Assert.Equal("failed", job.Status); Assert.Equal("conflict", job.ErrorCode);
            Assert.Empty(await db.LabResults.ToArrayAsync()); Assert.Single(await db.LabReportVersions.ToArrayAsync());
            if (!mutateHash) Assert.Equal("Synthetic expert correction", (await db.LabReports.SingleAsync()).LabName);
        }
    }

    [PostgresFact]
    public async Task PartialExtractionIsDraftAndEmptyMalformedTimeoutOrUnavailableNeverSucceed()
    {
        foreach (var mode in new[] { "partial", "none", "malformed", "processing_timeout", "ocr_unavailable" })
        {
            var fake = new ExtractionFake { Mode = mode }; await using var f = await AnalysisHost(fake); var p = await Seed(f);
            using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
            var report = await Upload(owner); await Authorize(f, p, owner, report); var started = await Start(expert, report.Id, 1);
            await Process(f); await using var db = f.Database(); var job = await db.LabProcessingJobs.SingleAsync();
            Assert.Equal(mode == "partial" ? "succeeded" : "failed", job.Status);
            if (mode == "partial") { Assert.Equal("pending_review", (await db.LabResults.SingleAsync()).ReviewStatus); Assert.Contains("unsupported_document_layout", (await db.LabResults.SingleAsync()).WarningsJson); }
            else { Assert.Empty(await db.LabResults.ToArrayAsync()); Assert.Single(await db.LabReportVersions.ToArrayAsync()); }
            using var response = await expert.GetAsync($"{Root}/{report.Id}/analyses/{started.Id}"); await Status(response, 200);
            Assert.DoesNotContain("Sensitive", await response.Content.ReadAsStringAsync()); Assert.DoesNotContain("Sensitive", f.Logs);
        }
    }

    [PostgresFact]
    public async Task CleanupRetriesRemoveExtractionSnapshotsVerificationAndNotesBeforeMarkingPurged()
    {
        var storage = new FailingDeleteStorage();
        await using var f = await Host(new TestScanner(), services: s =>
        {
            s.PostConfigure<LabAnalysisOptions>(o => { o.Enabled = true; o.ServiceAddress = "http://127.0.0.1:8097"; o.ServiceKey = new string('a', 64); });
            foreach (var d in s.Where(x => x.ServiceType == typeof(IHostedService) && x.ImplementationType == typeof(LabAnalysisWorker)).ToArray()) s.Remove(d);
            s.RemoveAll<ILabExtractionClient>(); s.AddSingleton<ILabExtractionClient>(new ExtractionFake());
            s.RemoveAll<ILabDocumentStorage>(); s.AddSingleton<ILabDocumentStorage>(provider => { storage.Inner = ActivatorUtilities.CreateInstance<LocalLabDocumentStorage>(provider); return storage; });
        });
        var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var report = await Upload(owner); await Authorize(f, p, owner, report); await Start(expert, report.Id, 1); await Process(f);
        await using var db = f.Database(); var version = await db.LabReportVersions.SingleAsync(x => x.VersionNumber == 2); var consent = await db.ConsentRecords.SingleAsync();
        db.LabReportVerifications.Add(new LabReportVerification { LabReportVersionId = version.Id, VerifiedByUserId = p.Expert.Id, DietitianId = p.Dietitian.Id,
            RelationshipId = p.Relationship.Id, ConsentRecordId = consent.Id, CreatedAt = DateTimeOffset.UtcNow });
        db.LabInsights.Add(new LabInsight { LabReportVersionId = version.Id, RelationshipId = p.Relationship.Id, AuthorUserId = p.Expert.Id, CreatedAt = DateTimeOffset.UtcNow, Summary = "Synthetic private note" });
        await db.SaveChangesAsync(); using var deleted = await owner.DeleteAsync($"{Root}/{report.Id}"); await Status(deleted, 204);
        storage.Fail = true;
        await using (var scope = f.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<LabDocumentMaintenance>().RunAsync(default);
        Assert.Equal("pending_deletion", (await db.LabReportDocuments.SingleAsync()).Status); Assert.NotEmpty(await db.LabInsights.ToListAsync());
        storage.Fail = false;
        await using (var scope = f.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<LabDocumentMaintenance>().RunAsync(default);
        db.ChangeTracker.Clear(); Assert.Equal("deleted", (await db.LabReportDocuments.SingleAsync()).Status);
        Assert.Empty(await db.LabResults.ToListAsync()); Assert.Empty(await db.LabProcessingJobs.ToListAsync()); Assert.Empty(await db.LabReportVersions.ToListAsync());
        Assert.Empty(await db.LabReportVerifications.ToListAsync()); Assert.Empty(await db.LabInsights.ToListAsync()); Assert.DoesNotContain("Synthetic private note", f.Logs);
    }

    private sealed class ExtractionFake : ILabExtractionClient
    {
        internal bool Pause;
        internal string Mode = "complete";
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<LabExtraction> ExtractAsync(byte[] bytes, LabReportDocument document, CancellationToken token)
        {
            Entered.TrySetResult(); if (Pause) await Release.Task.WaitAsync(TimeSpan.FromSeconds(30)); // Deliberately ignores cancellation: late remote response.
            if (Mode is "ocr_unavailable" or "processing_timeout") throw new LabExtractionException(Mode);
            if (Mode == "malformed") return new("{\"Sensitive\":\"invalid output\"}", "bad", "bad", "bad", "complete", []);
            var evidence = LabAnalysisTests.EvidenceFor(document, Mode);
            if (Mode == "none") evidence["results"] = new JsonArray();
            if (Mode == "partial") evidence["warnings"] = new JsonArray("unsupported_document_layout");
            return LabAnalysisTests.Extract(evidence, document);
        }
    }
}
