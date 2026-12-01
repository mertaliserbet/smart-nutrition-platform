using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Features.LabReports;
using SmartNutrition.Api.Features.Relationships;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Tests;

public sealed partial class LabReportApiTests
{
    [PostgresClamAvFact]
    public async Task RealScannerUploadShareReviewVerifyNoteAndWithdrawalUseTheActualApi()
    {
        await using var f = await Host(ClamAvScannerTests.LocalScanner()); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var report = await Upload(owner); await Authorize(f, p, owner, report);
        using var document = await expert.GetAsync($"{Root}/{report.Id}/document"); await Status(document, 200);
        var corrected = await Correct(expert, report.Id, 1, [new { operation = "add", testCode = "2345-7", testName = "Glucose [Mass/volume] in Serum or Plasma", rawValue = "3", value = 3,
            comparator = "equal", unit = "mg/dL", referenceLow = 1, referenceHigh = 2, dateKind = "unknown" }]);
        await using var db = f.Database(); var row = await db.LabResults.SingleAsync();
        corrected = await Correct(expert, report.Id, corrected.VersionNumber, [new { operation = "update", resultId = row.Id, reviewStatus = "accepted" }]);
        using var results = await expert.GetAsync($"{Root}/{report.Id}/results?page=1&pageSize=10&versionNumber={corrected.VersionNumber}"); await Status(results, 200);
        var result = (await results.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items")[0]; Assert.Equal("high", result.GetProperty("flag").GetString());
        using var verified = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = corrected.VersionNumber }); await Status(verified, 201);
        using var note = await expert.PostAsJsonAsync($"{Root}/{report.Id}/insights", new { expectedVersionNumber = corrected.VersionNumber, summary = "Synthetic integrated note" }); await Status(note, 201);
        using var notes = await expert.GetAsync($"{Root}/{report.Id}/insights?page=1&pageSize=10&versionNumber={corrected.VersionNumber}"); await Status(notes, 200);
        Assert.Equal(2, (await notes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalCount").GetInt32());
        var consent = await db.ConsentRecords.SingleAsync(); using var withdrawn = await owner.PostAsync($"/api/v1/consent-records/{consent.Id}/withdraw", null); await Status(withdrawn, 204);
        using var denied = await expert.GetAsync($"{Root}/{report.Id}/insights?page=1&pageSize=10&versionNumber={corrected.VersionNumber}"); await Status(denied, 403);
    }
    private static async Task<LabReportSummaryResponse> Correct(HttpClient expert, Guid report, int expectedVersionNumber, object[] resultChanges, string reason = "Synthetic review")
    {
        using var response = await expert.PatchAsJsonAsync($"{Root}/{report}", new { expectedVersionNumber, reason, resultChanges });
        await Status(response, 200); return (await response.Content.ReadFromJsonAsync<LabReportSummaryResponse>())!;
    }
    private static async Task<LabReportSummaryResponse> AddManualRow(HttpClient expert, Guid report) => await Correct(expert, report, 1,
        [new { operation = "add", testName = "Synthetic manual analyte", rawValue = "Negatif", value = (decimal?)null, dateKind = "unknown" }]);

    [PostgresFact]
    public async Task SharingOnlyConsentNeverAuthorizesManualCreationEvenWithExtractionOffline()
    {
        await using var f = await Host(new TestScanner()); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        using var consentResponse = await owner.PostAsJsonAsync("/api/v1/consent-records", new { relationshipId = p.Relationship.Id, consentType = "lab_report_sharing", scope = "relationship", granted = true, policyVersion = LabConsentPolicy.LegacySyntheticVersion });
        await Status(consentResponse, 201); var consent = (await consentResponse.Content.ReadFromJsonAsync<ConsentRecordResponse>())!;
        using var granted = await Grant(owner, p.Relationship.Id, consent.Id); await Status(granted, 201);
        var input = new { clientId = p.Client.Id, results = new[] { new { testName = "Synthetic", rawValue = "0", dateKind = "unknown" } } };
        using var blocked = await expert.PostAsJsonAsync(Root, input); await Status(blocked, 403);
        using var clientDenied = await owner.PostAsJsonAsync(Root, input); await Status(clientDenied, 403);
        await using var db = f.Database(); Assert.Empty(await db.LabReports.ToListAsync()); Assert.Empty(await db.LabReportShares.ToListAsync());
    }

    [PostgresFact]
    public async Task ManualPurposeNeedsExplicitNewAcceptanceAndPermissionBindingAndWorksWithoutOcr()
    {
        await using var f = await Host(new TestScanner()); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        using var oldConsent = await owner.PostAsJsonAsync("/api/v1/consent-records", new { relationshipId = p.Relationship.Id, consentType = "lab_report_sharing", scope = "relationship", granted = true, policyVersion = LabConsentPolicy.LegacySyntheticVersion });
        await Status(oldConsent, 201); var old = (await oldConsent.Content.ReadFromJsonAsync<ConsentRecordResponse>())!;
        using var grant = await Grant(owner, p.Relationship.Id, old.Id); await Status(grant, 201);
        var permissionId = (await grant.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var input = new { clientId = p.Client.Id, labName = "Synthetic manual lab", results = new[] { new { testName = "Synthetic", rawValue = "0", value = 0, dateKind = "unknown" } } };
        var current = await Consent(owner, p.Relationship.Id);
        using var notAutomatic = await expert.PostAsJsonAsync(Root, input); await Status(notAutomatic, 403);
        using var bind = await owner.PatchAsJsonAsync($"{Permissions}/{permissionId}", new { isGranted = true, consentRecordId = current.Id }); await Status(bind, 200);
        using var create = await expert.PostAsJsonAsync(Root, input); await Status(create, 201);
        var report = (await create.Content.ReadFromJsonAsync<LabReportSummaryResponse>())!; Assert.Equal("manual", report.Source); Assert.Null(report.Document); Assert.Equal(1, report.VersionNumber);
        Assert.Equal("unverified", report.VerificationStatus); Assert.Null(report.ProcessingStatus); Assert.NotNull(create.Headers.Location);
        await using var db = f.Database(); var row = await db.LabResults.SingleAsync(); Assert.Equal("manual", row.Source); Assert.Equal("pending_review", row.ReviewStatus); Assert.Equal(0m, row.Value);
        Assert.Equal(p.Relationship.Id, (await db.LabReportShares.SingleAsync()).RelationshipId); Assert.Empty(await db.LabProcessingJobs.ToListAsync());
        using var metadata = await owner.GetAsync($"{Root}/{report.Id}"); await Status(metadata, 200);
        using var withdrawal = await owner.PostAsync($"/api/v1/consent-records/{current.Id}/withdraw", null); await Status(withdrawal, 204);
        using var closed = await expert.PostAsJsonAsync(Root, input); await Status(closed, 403);
        using var ownData = await owner.GetAsync($"{Root}/{report.Id}"); await Status(ownData, 200);
    }

    [PostgresFact]
    public async Task ExpandedCatalogIdentityIsAnExplicitReviewedVersionAndDoesNotGuessFromAnAlias()
    {
        await using var f = await Host(new TestScanner()); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var consent = await Consent(owner, p.Relationship.Id);
        using var grant = await Grant(owner, p.Relationship.Id, consent.Id); await Status(grant, 201);
        using var create = await expert.PostAsJsonAsync(Root, new { clientId = p.Client.Id, results = new[] {
            new { testName = "Ferritin Serum", rawValue = "3", value = 3, comparator = "equal", unit = "ng/mL", referenceLow = 1, referenceHigh = 2, dateKind = "unknown" } } });
        await Status(create, 201); var report = (await create.Content.ReadFromJsonAsync<LabReportSummaryResponse>())!;
        await using var db = f.Database(); var row = await db.LabResults.SingleAsync();
        await Correct(expert, report.Id, 1, [new { operation = "update", resultId = row.Id, reviewStatus = "accepted" }]);
        await db.Entry(row).ReloadAsync(); Assert.Equal("unknown", row.Flag);
        var identified = await Correct(expert, report.Id, 2, [new { operation = "update", resultId = row.Id,
            testCode = "2276-4", testName = "Ferritin [Mass/volume] in Serum or Plasma", unit = "ng/mL", reviewStatus = "accepted" }]);
        await db.Entry(row).ReloadAsync(); Assert.Equal("high", row.Flag); Assert.Equal(3, row.Value);
        using var verify = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = identified.VersionNumber }); await Status(verify, 201);
        var original = await db.LabReportVersions.SingleAsync(x => x.LabReportId == report.Id && x.VersionNumber == 1);
        var snapshot = JsonSerializer.Deserialize<LabReportSnapshot>(original.SnapshotJson, LabHttp.Json)!;
        Assert.Equal("Ferritin Serum", snapshot.Results[0].TestName); Assert.Null(snapshot.Results[0].TestCode);
        Assert.Equal("unknown", snapshot.Results[0].Flag);
        Assert.Contains(LabAnalyteUnits.Version, (await db.LabInsights.SingleAsync()).LimitationsJson);
    }

    [PostgresFact]
    public async Task ReferenceRegistryCannotReinterpretAnExistingSnapshotAtVerification()
    {
        await using var f = await Host(new TestScanner()); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var report = await Upload(owner); await Authorize(f, p, owner, report);
        await using var db = f.Database(); var entity = await db.LabReports.SingleAsync();
        var row = new LabResult { LabReportId = report.Id, Source = "manual", TestCode = "2345-7", TestName = "Glucose [Mass/volume] in Serum or Plasma",
            RawValue = "3", Value = 3, Comparator = "equal", Unit = "mg/dL", ReferenceLow = 1, ReferenceHigh = 2, ReviewStatus = "accepted", Flag = "unknown" };
        entity.VersionNumber = 2; db.LabResults.Add(row); var legacySnapshot = LabReviewContent.Snapshot(entity, [row]);
        db.LabReportVersions.Add(new LabReportVersion { LabReportId = report.Id, VersionNumber = 2, RecordedByUserId = p.Expert.Id,
            CreatedAt = DateTimeOffset.UtcNow, Reason = "synthetic_legacy_review", SnapshotJson = legacySnapshot });
        await db.SaveChangesAsync();
        // PostgreSQL jsonb normalizes property order/spacing on initial storage.
        legacySnapshot = (await db.LabReportVersions.AsNoTracking().SingleAsync(x => x.VersionNumber == 2)).SnapshotJson;
        using var blocked = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = 2 }); await Status(blocked, 409);
        Assert.Empty(await db.LabReportVerifications.ToListAsync()); Assert.Empty(await db.LabInsights.ToListAsync());
        await Correct(expert, report.Id, 2, [new { operation = "update", resultId = row.Id, reviewStatus = "pending_review" }]);
        await Correct(expert, report.Id, 3, [new { operation = "update", resultId = row.Id, reviewStatus = "accepted" }]);
        using var proof = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = 4 }); await Status(proof, 201);
        Assert.Equal(legacySnapshot, (await db.LabReportVersions.AsNoTracking().SingleAsync(x => x.VersionNumber == 2)).SnapshotJson);
        Assert.Equal("high", (await db.LabResults.AsNoTracking().SingleAsync()).Flag);
    }

    [PostgresFact]
    public async Task ManualCorrectionVerificationAndVersionNotesWorkWithoutOcrAndPreserveHistory()
    {
        await using var f = await Host(new TestScanner()); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var report = await Upload(owner); await Authorize(f, p, owner, report);
        await AddManualRow(expert, report.Id);
        using var pending = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = 2 }); await Status(pending, 422);
        await using var db = f.Database(); var row = await db.LabResults.SingleAsync(); var original = (await db.LabReportVersions.SingleAsync(x => x.VersionNumber == 2)).SnapshotJson;
        var accepted = await Correct(expert, report.Id, 2, [new { operation = "update", resultId = row.Id, reviewStatus = "accepted" }]); Assert.Equal(3, accepted.VersionNumber);
        var requests = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = 3 })));
        Assert.Single(requests, x => (int)x.StatusCode == 201);
        var ids = new HashSet<Guid>();
        foreach (var response in requests) { Assert.Contains((int)response.StatusCode, new[] { 200, 201 }); ids.Add((await response.Content.ReadFromJsonAsync<LabReportVerificationResponse>())!.Id); response.Dispose(); }
        Assert.Single(ids); Assert.Single(await db.LabReportVerifications.ToListAsync()); Assert.Single(await db.LabInsights.ToListAsync());
        var verification = await db.LabReportVerifications.SingleAsync(); Assert.Equal(p.Relationship.Id, verification.RelationshipId); Assert.Equal(p.Dietitian.Id, verification.DietitianId); Assert.Equal((await db.ConsentRecords.SingleAsync()).Id, verification.ConsentRecordId);
        var summary = string.Concat(Enumerable.Repeat("🧪", 8000));
        using var note = await expert.PostAsJsonAsync($"{Root}/{report.Id}/insights", new { expectedVersionNumber = 3, summary }); await Status(note, 201);
        var written = (await note.Content.ReadFromJsonAsync<LabInsightResponse>())!; Assert.Equal("expert_note", written.Method); Assert.Null(written.ModelVersion);
        using var tooLong = await expert.PostAsJsonAsync($"{Root}/{report.Id}/insights", new { expectedVersionNumber = 3, summary = summary + "a" }); await Status(tooLong, 422);
        using var noOp = await expert.PatchAsJsonAsync($"{Root}/{report.Id}", new { expectedVersionNumber = 3, reason = "Synthetic no-op", labName = (string?)null }); await Status(noOp, 200);
        Assert.Equal(3, (await noOp.Content.ReadFromJsonAsync<LabReportSummaryResponse>())!.VersionNumber);
        using var changed = await expert.PatchAsJsonAsync($"{Root}/{report.Id}", new { expectedVersionNumber = 3, reason = "Synthetic metadata", labName = "Synthetic revised lab" }); await Status(changed, 200);
        Assert.Equal("stale", (await changed.Content.ReadFromJsonAsync<LabReportSummaryResponse>())!.VerificationStatus);
        using var staleNote = await expert.PostAsJsonAsync($"{Root}/{report.Id}/insights", new { expectedVersionNumber = 4, summary = "Synthetic stale" }); await Status(staleNote, 409);
        using var oldNotes = await expert.GetAsync($"{Root}/{report.Id}/insights?page=1&pageSize=1&versionNumber=3"); await Status(oldNotes, 200);
        Assert.Equal(2, (await oldNotes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalCount").GetInt32());
        using var newNotes = await expert.GetAsync($"{Root}/{report.Id}/insights?page=1&pageSize=10&versionNumber=4"); await Status(newNotes, 200);
        Assert.Equal(0, (await newNotes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalCount").GetInt32());
        Assert.Equal(original, (await db.LabReportVersions.AsNoTracking().SingleAsync(x => x.VersionNumber == 2)).SnapshotJson);
        Assert.Equal("unknown", (await db.LabResults.AsNoTracking().SingleAsync()).Flag); Assert.Empty(await db.LabProcessingJobs.ToListAsync()); Assert.DoesNotContain(summary, f.Logs);
    }

    [PostgresFact]
    public async Task PatchKeepsNullOmissionIdentityAndExtractionEvidenceAndFencesLateOcr()
    {
        var fake = new ExtractionFake { Pause = true }; await using var f = await AnalysisHost(fake); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var report = await Upload(owner, new() { ["labName"] = "Synthetic initial", ["collectedDate"] = "2026-11-29" }); await Authorize(f, p, owner, report);
        await Start(expert, report.Id, 1); var work = Process(f); await fake.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await AddManualRow(expert, report.Id);
        fake.Release.TrySetResult(); await work;
        await using var db = f.Database(); var job = await db.LabProcessingJobs.SingleAsync(); Assert.Equal("conflict", job.ErrorCode);
        var row = await db.LabResults.SingleAsync();
        using var change = await expert.PatchAsJsonAsync($"{Root}/{report.Id}", new { expectedVersionNumber = 2, reason = "Synthetic correction", labName = (string?)null,
            resultChanges = new[] { new { operation = "update", resultId = row.Id, value = -1.25m } } }); await Status(change, 200);
        var metadata = (await change.Content.ReadFromJsonAsync<LabReportSummaryResponse>())!; Assert.Null(metadata.LabName); Assert.Equal(report.CollectedDate, metadata.CollectedDate);
        using var conflict = await expert.PatchAsJsonAsync($"{Root}/{report.Id}", new { expectedVersionNumber = 2, reason = "Synthetic late patch", labName = "Stale" }); await Status(conflict, 409);
        db.ChangeTracker.Clear(); var current = await db.LabResults.SingleAsync(); Assert.Equal(row.Id, current.Id); Assert.Equal("Negatif", current.RawValue); Assert.Equal(-1.25m, current.Value);
        Assert.Equal(3, await db.LabReportVersions.CountAsync());
        Assert.Equal(report.Document!.Id, (await db.LabReportDocuments.SingleAsync()).Id);
    }

    [PostgresFact]
    public async Task NewExpertRelationshipDoesNotInheritNotesOrVerificationAuthority()
    {
        await using var f = await Host(new TestScanner()); var p = await Seed(f); var other = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian"); using var next = Bearer(f, other.Expert, "dietitian");
        var report = await Upload(owner); await Authorize(f, p, owner, report); await AddManualRow(expert, report.Id);
        await using var db = f.Database(); var row = await db.LabResults.SingleAsync();
        await Correct(expert, report.Id, 2, [new { operation = "update", resultId = row.Id, reviewStatus = "accepted" }]);
        using var verified = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = 3 }); await Status(verified, 201);
        using var ended = await owner.PostAsync($"/api/v1/dietitian-relationships/{p.Relationship.Id}/end", null); await Status(ended, 200);
        var relation = new DietitianClientRelationship(p.Client.Id, other.Dietitian.Id, DateTimeOffset.UtcNow); relation.Respond(RelationshipStatus.Active, DateTimeOffset.UtcNow); db.DietitianClientRelationships.Add(relation); await db.SaveChangesAsync();
        var consent = await Consent(owner, relation.Id); using var grant = await Grant(owner, relation.Id, consent.Id); await Status(grant, 201); using var share = await Share(owner, report.Id, relation.Id, true); await Status(share, 200);
        using var notes = await next.GetAsync($"{Root}/{report.Id}/insights?page=1&pageSize=10&versionNumber=3"); await Status(notes, 200); Assert.Equal(0, (await notes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalCount").GetInt32());
        using var repeat = await next.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = 3 }); await Status(repeat, 409);
        using var note = await next.PostAsJsonAsync($"{Root}/{report.Id}/insights", new { expectedVersionNumber = 3, summary = "Synthetic foreign note" }); await Status(note, 409);
        using var old = await expert.GetAsync($"{Root}/{report.Id}/insights?page=1&pageSize=10&versionNumber=3"); await Status(old, 404);
        Assert.Single(await db.LabReportVerifications.ToListAsync());
        var restarted = await Correct(next, report.Id, 3, [new { operation = "update", resultId = row.Id, reviewStatus = "pending_review", reviewReason = (string?)null }], "Synthetic new relationship review");
        Assert.Equal(4, restarted.VersionNumber); Assert.Equal("stale", restarted.VerificationStatus);
        await Correct(next, report.Id, 4, [new { operation = "update", resultId = row.Id, reviewStatus = "accepted" }]);
        using var ownProof = await next.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = 5 }); await Status(ownProof, 201);
        using var ownNote = await next.PostAsJsonAsync($"{Root}/{report.Id}/insights", new { expectedVersionNumber = 5, summary = "Synthetic new relationship note" }); await Status(ownNote, 201);
        using var currentNotes = await next.GetAsync($"{Root}/{report.Id}/insights?page=1&pageSize=10&versionNumber=5"); await Status(currentNotes, 200);
        Assert.DoesNotContain("Synthetic foreign note", await currentNotes.Content.ReadAsStringAsync());
    }

    [PostgresFact]
    public async Task ReviewWritesRecheckGrantAfterWaitingForClientLock()
    {
        foreach (var action in new[] { "patch", "verify", "note" })
        {
            var probe = new WriteProbe("SELECT * FROM client_profiles"); await using var f = await Host(new TestScanner(), interceptor: probe); var p = await Seed(f);
            using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
            var report = await Upload(owner); await Authorize(f, p, owner, report); await AddManualRow(expert, report.Id);
            await using var db = f.Database(); var row = await db.LabResults.SingleAsync(); await Correct(expert, report.Id, 2, [new { operation = "update", resultId = row.Id, reviewStatus = "accepted" }]);
            if (action == "note") { using var verified = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = 3 }); await Status(verified, 201); }
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.ClientProfiles.FromSqlInterpolated($"SELECT * FROM client_profiles WHERE id = {p.Client.Id} FOR UPDATE").AsNoTracking().SingleAsync(); probe.Armed = true;
            var write = action == "patch" ? expert.PatchAsJsonAsync($"{Root}/{report.Id}", new { expectedVersionNumber = 3, reason = "Synthetic blocked", labName = "Synthetic blocked" })
                : action == "verify" ? expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = 3 })
                : expert.PostAsJsonAsync($"{Root}/{report.Id}/insights", new { expectedVersionNumber = 3, summary = "Synthetic blocked" });
            await probe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await db.ConsentRecords.ExecuteUpdateAsync(s => s.SetProperty(x => x.WithdrawnAt, DateTimeOffset.UtcNow)); await tx.CommitAsync(); probe.Release.TrySetResult();
            using var denied = await write; await Status(denied, 403);
            Assert.Equal(3, (await db.LabReports.AsNoTracking().SingleAsync()).VersionNumber); Assert.DoesNotContain(await db.LabInsights.ToListAsync(), x => x.Summary == "Synthetic blocked");
        }
    }

    [PostgresFact]
    public async Task ReviewRoutesPreserveCookieCsrfAndRejectUnauthorizedReadsAndServerAssignedFields()
    {
        await using var f = await Host(new TestScanner(), web: true); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian"); using var web = f.Client();
        var report = await Upload(owner); await Authorize(f, p, owner, report); await Login(web, p.Expert.Email);
        foreach (var endpoint in new[] { "verifications", "insights" })
        {
            using var noOrigin = await web.PostAsJsonAsync($"{Root}/{report.Id}/{endpoint}", new { expectedVersionNumber = 1 }); await Status(noOrigin, 403);
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{Root}/{report.Id}/{endpoint}") { Content = JsonContent.Create(new { expectedVersionNumber = 1 }) }; request.Headers.Add("Origin", "https://localhost");
            using var noCsrf = await web.SendAsync(request); await Status(noCsrf, 400);
        }
        using var ownerNotes = await owner.GetAsync($"{Root}/{report.Id}/insights?page=1&pageSize=10&versionNumber=1"); await Status(ownerNotes, 403);
        using var forged = await expert.PostAsJsonAsync($"{Root}/{report.Id}/insights", new { expectedVersionNumber = 1, summary = "Synthetic", method = "reference_rules" }); await Status(forged, 400);
        using var hugeSmall = await expert.PostAsync($"{Root}/{report.Id}/verifications", new StringContent("{\"expectedVersionNumber\":1}" + new string(' ', 4096), Encoding.UTF8, "application/json")); await Status(hugeSmall, 413);
        using var malformed = await expert.PatchAsJsonAsync($"{Root}/{report.Id}", new { expectedVersionNumber = 1, reason = "Synthetic", resultChanges = new[] { new { operation = "add", testName = "Synthetic", dateKind = "unknown", flag = "normal" } } }); await Status(malformed, 400);
        using var unshared = await Share(owner, report.Id, p.Relationship.Id, false); await Status(unshared, 200);
        using var denied = await expert.PostAsJsonAsync($"{Root}/{report.Id}/verifications", new { expectedVersionNumber = 1 }); await Status(denied, 403);
    }
}

public sealed class PostgresClamAvFactAttribute : FactAttribute
{
    public PostgresClamAvFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.ConnectionVariable)) ||
            !int.TryParse(Environment.GetEnvironmentVariable(LocalClamAvFactAttribute.PortVariable), out _))
            Skip = "Set the dedicated PostgreSQL connection and local ClamAV test port for the real document pipeline.";
    }
}
