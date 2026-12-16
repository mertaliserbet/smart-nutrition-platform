using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Npgsql;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Features.LabReports;
using SmartNutrition.Api.Features.Relationships;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Tests;

public sealed partial class LabReportApiTests
{
    private const string Root = "/api/v1/lab-reports";
    private const string Permissions = "/api/v1/data-sharing-permissions";
    private const string Password = "Synthetic lab password1!";
    private sealed record Pair(User Owner, ClientProfile Client, User Expert, DietitianProfile Dietitian, DietitianClientRelationship Relationship);

    [PostgresFact]
    public async Task PolicyRequiresClientIdentityAndRealConsentPinsThePublishedText()
    {
        const string version = "integration-policy-v3";
        const string text = "Synthetic integration fixture. This is not a legal consent text.";
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        var scanner = new TestScanner(); var storage = new FailingDeleteStorage();
        await using var f = await Host(scanner, services =>
        {
            services.PostConfigure<LabReportOptions>(options =>
            {
                options.RealDataEnabled = true;
                options.PolicyVersion = version;
                options.PolicyText = text;
                options.PolicyTextHash = hash;
            });
            services.RemoveAll<ILabDocumentStorage>(); services.AddSingleton<ILabDocumentStorage>(storage);
        }, enabled: false);
        var pair = await Seed(f);
        using var owner = Bearer(f, pair.Owner, "client");
        using var expert = Bearer(f, pair.Expert, "dietitian");
        using var anonymous = f.Client(false);
        const string endpoint = "/api/v1/consent-records/policy";
        using var denied = await expert.GetAsync(endpoint); await Status(denied, 403);
        using var unauthenticated = await anonymous.GetAsync(endpoint); await Status(unauthenticated, 401);
        using var badQuery = await owner.GetAsync(endpoint + "?version=fake"); await Status(badQuery, 400);
        using var closed = await owner.GetAsync(endpoint); await Status(closed, 200);
        var unavailable = (await closed.Content.ReadFromJsonAsync<LabReportCapabilitiesResponse>())!;
        Assert.Equal(new LabConsentPolicyResponse(version, text, hash), unavailable.Policy);
        Assert.False(unavailable.IsSynthetic); Assert.False(unavailable.CanUpload); Assert.False(unavailable.CanCreateConsent); Assert.False(unavailable.CanShare);

        var input = new { relationshipId = pair.Relationship.Id, consentType = "lab_report_sharing", scope = "relationship", granted = true, policyVersion = version };
        async Task Post(string? tag, int status, string? selectedVersion = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/consent-records")
            { Content = JsonContent.Create(input with { policyVersion = selectedVersion ?? version }) };
            if (tag is not null) request.Headers.TryAddWithoutValidation("If-Match", tag);
            using var response = await owner.SendAsync(request); await Status(response, status);
        }
        await Post($"\"{hash}\"", 422);
        storage.ReadyForRealData = true;
        await Post($"\"{hash}\"", 422);
        scanner.Ready = true;
        using var opened = await owner.GetAsync(endpoint); await Status(opened, 200);
        var available = (await opened.Content.ReadFromJsonAsync<LabReportCapabilitiesResponse>())!;
        Assert.True(available.CanUpload && available.CanCreateConsent && available.CanShare);
        await Post(null, 412);
        await Post("*", 412);
        await Post($"W/\"{hash}\"", 412);
        await Post($"\"{hash}\", \"{hash}\"", 412);
        await Post($"\"{new string('f', 64)}\"", 412);
        await Post($"\"{hash}\"", 412, "integration-policy-old");
        await using var database = f.Database(); Assert.Empty(await database.ConsentRecords.ToListAsync());
        await Post($"\"{hash}\"", 201);
        var record = await database.ConsentRecords.SingleAsync();
        Assert.Equal(hash, record.PolicyTextHash); Assert.Equal(version, record.PolicyVersion);
        Assert.Empty(await database.DataSharingPermissions.ToListAsync());
    }

    [PostgresFact]
    public async Task UploadCreatesOnlyQuarantinedVersionOneAndMetadataHasExactApprovedFields()
    {
        await using var f = await Host(); var pair = await Seed(f); using var owner = Bearer(f, pair.Owner, "client");
        var report = await Upload(owner, fields: new() { ["collectedDate"] = "2026-11-29" });
        Assert.Equal(1, report.VersionNumber); Assert.Null(report.ProcessingStatus); Assert.Equal("unverified", report.VerificationStatus);
        Assert.Equal("quarantined", report.Document!.Status); Assert.Equal("image/png", report.Document.MediaType);
        Assert.Null(report.CollectedAt); Assert.Equal(new DateOnly(2026, 11, 29), report.CollectedDate);
        using var response = await owner.GetAsync($"{Root}/{report.Id}"); await Status(response, 200);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new[] { "clientId", "collectedAt", "collectedDate", "createdAt", "document", "id", "labName", "processingStatus", "source", "updatedAt", "verificationStatus", "versionNumber" }, json.EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal(new[] { "id", "mediaType", "originalFileName", "pageCount", "sizeBytes", "status" }, json.GetProperty("document").EnumerateObject().Select(x => x.Name).Order());
        await using var db = f.Database(); Assert.Empty(await db.DataSharingPermissions.ToListAsync()); Assert.Empty(await db.LabReportShares.ToListAsync());
        var version = await db.LabReportVersions.SingleAsync(); Assert.Equal(1, version.VersionNumber);
        Assert.Equal("document_uploaded", version.Reason); Assert.DoesNotContain("storage", version.SnapshotJson);
        using var quarantined = await owner.GetAsync($"{Root}/{report.Id}/document"); await Status(quarantined, 409);
        using var analyses = await owner.PostAsJsonAsync($"{Root}/{report.Id}/analyses", new { expectedVersionNumber = 1 }); await Status(analyses, 403);
        Assert.DoesNotContain("synthetic-original", f.Logs); Assert.DoesNotContain("snapshotJson", await response.Content.ReadAsStringAsync());
    }

    [PostgresFact]
    public async Task OwnershipAndProfileContextsAreIndependentOfRelationshipsAndAdminCannotRead()
    {
        await using var f = await Host(web: true); var p = await Seed(f, dual: true); var other = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); var report = await Upload(owner);
        using var stranger = Bearer(f, other.Owner, "client");
        foreach (var path in new[] { $"{Root}/{report.Id}", $"{Root}/{report.Id}/document", $"{Root}/{Guid.NewGuid()}" })
        { using var result = await stranger.GetAsync(path); await Status(result, 404); }
        using var expert = Bearer(f, p.Expert, "dietitian"); using var noGrant = await expert.GetAsync($"{Root}/{report.Id}"); await Status(noGrant, 403);
        using var dualClient = Bearer(f, p.Expert, "client"); using var dualForeign = await dualClient.GetAsync($"{Root}/{report.Id}"); await Status(dualForeign, 404);
        using var selfUpload = await dualClient.PostAsync(Root, Form()); await Status(selfUpload, 201);
        using var dualWrongContext = await expert.PostAsync(Root, Form()); await Status(dualWrongContext, 403);
        using var badContext = Bearer(f, p.Owner, "client"); badContext.DefaultRequestHeaders.Remove("X-Profile-Context"); badContext.DefaultRequestHeaders.Add("X-Profile-Context", new[] { "client", "dietitian" });
        using var invalid = await badContext.GetAsync(Root + "?page=1&pageSize=10"); await Status(invalid, 400);
        await using (var db = f.Database()) { var r = await db.DietitianClientRelationships.SingleAsync(x => x.Id == p.Relationship.Id); r.End(DateTimeOffset.UtcNow); await db.SaveChangesAsync(); }
        using var independent = await owner.GetAsync($"{Root}/{report.Id}"); await Status(independent, 200);
        var admin = new User(Guid.NewGuid(), Guid.NewGuid().ToString("N") + "@EXAMPLE.TEST", UserRole.Admin, Password, DateTimeOffset.UtcNow, new PasswordHasher<User>());
        using var scope = f.Services.CreateScope(); var mfa = scope.ServiceProvider.GetRequiredService<AdminMfaService>().Initialize(admin, DateTimeOffset.UtcNow);
        await using (var db = f.Database()) { db.Users.Add(admin); await db.SaveChangesAsync(); }
        using var web = f.Client(); await Login(web, admin.Email, mfa.RecoveryCodes[0]);
        using var denied = await web.GetAsync($"{Root}/{report.Id}/document"); await Status(denied, 403);
    }

    [PostgresFact]
    public async Task OneConsentCoversEveryReportOwnerCanHideOneAndWithdrawIsAtomicAppendOnly()
    {
        var scanner = new TestScanner(); await using var f = await Host(scanner); var p = await Seed(f); var other = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var report = await Upload(owner); await Scan(f, report.Document!.Id); var second = await Upload(owner); await Scan(f, second.Document!.Id);
        // Unhiding grants nothing by itself: without consent and category the expert still has no access.
        using var unhideOnly = await Share(owner, report.Id, p.Relationship.Id, true); await Status(unhideOnly, 200);
        using var noAccess = await expert.GetAsync($"{Root}/{report.Id}"); await Status(noAccess, 403);
        var consent = await Consent(owner, p.Relationship.Id);
        using var stillClosed = await expert.GetAsync($"{Root}/{report.Id}"); await Status(stillClosed, 403);
        using var noConsent = await owner.PostAsJsonAsync(Permissions, new { relationshipId = p.Relationship.Id, category = "lab_reports", isGranted = true }); await Status(noConsent, 422);
        using var foreignConsentOwner = Bearer(f, other.Owner, "client"); var foreignConsent = await Consent(foreignConsentOwner, other.Relationship.Id);
        using var wrong = await Grant(owner, p.Relationship.Id, foreignConsent.Id); await Status(wrong, 422);
        using var granted = await Grant(owner, p.Relationship.Id, consent.Id); await Status(granted, 201);
        var permission = (await granted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        // The relationship-wide consent covers every clean report, including later uploads, without a per-report step.
        using var visible = await expert.GetAsync($"{Root}/{report.Id}"); await Status(visible, 200);
        using var alsoVisible = await expert.GetAsync($"{Root}/{second.Id}"); await Status(alsoVisible, 200);
        using var hide = await Share(owner, second.Id, p.Relationship.Id, false); await Status(hide, 200);
        Assert.False((await hide.Content.ReadFromJsonAsync<LabReportShareResponse>())!.IsGranted);
        using var hidden = await expert.GetAsync($"{Root}/{second.Id}"); await Status(hidden, 403);
        using var hiddenDocument = await expert.GetAsync($"{Root}/{second.Id}/document"); await Status(hiddenDocument, 403);
        using var expertList = await expert.GetAsync($"/api/v1/dietitian/clients/{p.Client.Id}/lab-reports?page=1&pageSize=10"); await Status(expertList, 200);
        var listed = await expertList.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, listed.GetProperty("totalCount").GetInt32()); Assert.Equal(report.Id, listed.GetProperty("items")[0].GetProperty("id").GetGuid());
        using var unhide = await Share(owner, second.Id, p.Relationship.Id, true); await Status(unhide, 200);
        using var visibleAgain = await expert.GetAsync($"{Root}/{second.Id}"); await Status(visibleAgain, 200);
        using var withdrawn = await owner.PostAsync($"/api/v1/consent-records/{consent.Id}/withdraw", null); await Status(withdrawn, 204);
        using var repeated = await owner.PostAsync($"/api/v1/consent-records/{consent.Id}/withdraw", null); await Status(repeated, 204);
        using var revoked = await expert.GetAsync($"{Root}/{report.Id}/document"); await Status(revoked, 403);
        await using (var db = f.Database())
        { var c = await db.ConsentRecords.SingleAsync(x => x.Id == consent.Id); Assert.True(c.Granted); Assert.NotNull(c.WithdrawnAt);
          var grant = await db.DataSharingPermissions.SingleAsync(x => x.Id == permission); Assert.False(grant.IsGranted); Assert.Equal(consent.Id, grant.ConsentRecordId); }
        using var regrantOld = await owner.PatchAsJsonAsync($"{Permissions}/{permission}", new { isGranted = true, consentRecordId = consent.Id }); await Status(regrantOld, 422);
        var next = await Consent(owner, p.Relationship.Id); Assert.NotEqual(consent.Id, next.Id);
        using var list = await owner.GetAsync($"/api/v1/consent-records?relationshipId={p.Relationship.Id}&page=1&pageSize=10");
        Assert.Equal(2, (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalCount").GetInt32());
        using var notAutoGranted = await expert.GetAsync($"{Root}/{report.Id}"); await Status(notAutoGranted, 403);
    }

    [PostgresFact]
    public async Task EachRangeRechecksAllPermissionsAndReturnsBoundedNoStoreBytes()
    {
        await using var f = await Host(new TestScanner()); var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var r = await Upload(owner); await Authorize(f, p, owner, r);
        using var full = await expert.GetAsync($"{Root}/{r.Id}/document"); await Status(full, 200); Assert.Equal(LabDocumentTests.Png(), await full.Content.ReadAsByteArrayAsync());
        foreach (var header in new[] { "bytes=0-7", "bytes=-8", "bytes=3-" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{Root}/{r.Id}/document"); request.Headers.TryAddWithoutValidation("Range", header);
            using var result = await expert.SendAsync(request); await Status(result, 206); Assert.NotNull(result.Content.Headers.ContentRange);
            Assert.Equal(result.Content.Headers.ContentLength, (await result.Content.ReadAsByteArrayAsync()).LongLength);
        }
        using (var request = new HttpRequestMessage(HttpMethod.Get, $"{Root}/{r.Id}/document"))
        { request.Headers.TryAddWithoutValidation("Range", "bytes=0-1,4-5"); using var result = await expert.SendAsync(request); await Status(result, 416); Assert.Equal("bytes */" + r.Document!.SizeBytes, result.Content.Headers.ContentRange!.ToString()); }
        using var revoked = await Share(owner, r.Id, p.Relationship.Id, false); await Status(revoked, 200);
        using var nextRange = new HttpRequestMessage(HttpMethod.Get, $"{Root}/{r.Id}/document"); nextRange.Headers.TryAddWithoutValidation("Range", "bytes=0-7");
        using var denied = await expert.SendAsync(nextRange); await Status(denied, 403); Assert.Null(denied.Content.Headers.ContentRange);
        using var anonymous = f.Client(false); using var noIdentity = await anonymous.GetAsync($"{Root}/{r.Id}/document"); await Status(noIdentity, 401); Assert.Null(noIdentity.Headers.Location);
    }

    [PostgresFact]
    public async Task RolloutAndPolicyFailClosedButExistingRowsAndOldRelationshipRevocationsRemainAvailable()
    {
        await using var f = await Host(enabled: false, rollout: false); var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client");
        using var disabledPolicy = await owner.PostAsJsonAsync("/api/v1/consent-records", new { relationshipId = p.Relationship.Id, consentType = "lab_report_sharing", scope = "relationship", granted = true, policyVersion = LabConsentPolicy.SyntheticVersion }); await Status(disabledPolicy, 422);
        foreach (var granted in new[] { false, true })
        { using var blocked = await owner.PostAsJsonAsync(Permissions, new { relationshipId = p.Relationship.Id, category = "lab_reports", isGranted = granted }); await Status(blocked, 422); }
        await using var db = f.Database(); var now = DateTimeOffset.UtcNow;
        var consent = new ConsentRecord { UserId = p.Owner.Id, RelationshipId = p.Relationship.Id, PolicyVersion = "old-policy", PolicyTextHash = "synthetic", RecordedAt = now };
        db.ConsentRecords.Add(consent); var permission = new DataSharingPermission(p.Relationship.Id, true, now, "lab_reports", consent.Id); db.DataSharingPermissions.Add(permission);
        var report = new LabReport { ClientId = p.Client.Id, CreatedByUserId = p.Owner.Id, CreatedAt = now, UpdatedAt = now }; db.LabReports.Add(report);
        db.LabReportShares.Add(new LabReportShare { LabReportId = report.Id, RelationshipId = p.Relationship.Id, IsGranted = true, CreatedAt = now, UpdatedAt = now });
        var relation = await db.DietitianClientRelationships.SingleAsync(x => x.Id == p.Relationship.Id); relation.End(now); await db.SaveChangesAsync();
        using var list = await owner.GetAsync($"{Permissions}?relationshipId={relation.Id}&page=1&pageSize=10"); Assert.Equal(1, (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalCount").GetInt32());
        using var revokeCategory = await owner.PatchAsJsonAsync($"{Permissions}/{permission.Id}", new { isGranted = false, consentRecordId = consent.Id }); await Status(revokeCategory, 200);
        using var revokeReport = await Share(owner, report.Id, relation.Id, false); await Status(revokeReport, 200);
        using var revokeConsent = await owner.PostAsync($"/api/v1/consent-records/{consent.Id}/withdraw", null); await Status(revokeConsent, 204);
        using var noOp = await Share(owner, report.Id, relation.Id, false); await Status(noOp, 200);
    }

    [PostgresFact]
    public async Task RejectedAndUnavailableScansNeverEnableDownloadsOrSharing()
    {
        var scanner = new TestScanner { Outcome = LabDocumentScanResult.Unavailable }; await using var f = await Host(scanner); var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client");
        using var expert = Bearer(f, p.Expert, "dietitian");
        var r = await Upload(owner); await Scan(f, r.Document!.Id);
        using var quarantine = await owner.GetAsync($"{Root}/{r.Id}/document"); await Status(quarantine, 409);
        var consent = await Consent(owner, p.Relationship.Id); using var permission = await Grant(owner, p.Relationship.Id, consent.Id); await Status(permission, 201);
        // Consent and category are in place, yet an unscanned document stays invisible to the expert.
        using var quarantined = await expert.GetAsync($"{Root}/{r.Id}"); await Status(quarantined, 403);
        scanner.Throw = true; await using (var scope = f.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<LabDocumentMaintenance>().RunAsync(default);
        scanner.Throw = false; scanner.Outcome = LabDocumentScanResult.Rejected; await Scan(f, r.Document.Id);
        using var rejected = await owner.GetAsync($"{Root}/{r.Id}/document"); await Status(rejected, 409);
        using var rejectedForExpert = await expert.GetAsync($"{Root}/{r.Id}"); await Status(rejectedForExpert, 403);
        using var expertList = await expert.GetAsync($"/api/v1/dietitian/clients/{p.Client.Id}/lab-reports?page=1&pageSize=10"); await Status(expertList, 200);
        Assert.Equal(0, (await expertList.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalCount").GetInt32());
        Assert.DoesNotContain("synthetic-original", f.Logs);
    }

    [PostgresFact]
    public async Task DeleteWinsAgainstDelayedScanAndCleanupRetriesWithoutLosingItsDurableRecord()
    {
        var scanner = new TestScanner { Pause = true }; var wrapped = new FailingDeleteStorage();
        await using var f = await Host(scanner, services =>
        { services.RemoveAll<ILabDocumentStorage>(); services.AddSingleton<ILabDocumentStorage>(s => { wrapped.Inner = ActivatorUtilities.CreateInstance<LocalLabDocumentStorage>(s); return wrapped; }); });
        var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client"); var r = await Upload(owner);
        var scan = Scan(f, r.Document!.Id); await scanner.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var deleted = await owner.DeleteAsync($"{Root}/{r.Id}"); await Status(deleted, 204);
        scanner.Release.TrySetResult(); await scan;
        using var hidden = await owner.GetAsync($"{Root}/{r.Id}"); await Status(hidden, 404);
        wrapped.Fail = true;
        await using (var scope = f.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<LabDocumentMaintenance>().RunAsync(default);
        await using (var db = f.Database()) { var d = await db.LabReportDocuments.SingleAsync(); Assert.Equal("pending_deletion", d.Status); Assert.Null(d.PurgedAt); Assert.NotEmpty(await db.LabReportVersions.ToListAsync()); }
        wrapped.Fail = false;
        await using (var scope = f.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<LabDocumentMaintenance>().RunAsync(default);
        await using (var db = f.Database())
        { var d = await db.LabReportDocuments.SingleAsync(); Assert.Equal("deleted", d.Status); Assert.NotNull(d.PurgedAt); Assert.Empty(d.OriginalFileName); Assert.Empty(d.Sha256);
          Assert.True(d.PurgedAt - d.DeletedAt < TimeSpan.FromHours(24)); Assert.Empty(await db.LabReportVersions.ToListAsync()); Assert.Null((await db.LabReports.SingleAsync()).LabName);
          await Assert.ThrowsAsync<ResourceOperationException>(() => wrapped.OpenAsync(d.StorageKey, default)); }
    }

    [PostgresFact]
    public async Task RelationshipEndAndVerificationLossRevokeAccessWithoutTransferringOldGrants()
    {
        await using var f = await Host(new TestScanner()); var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var r = await Upload(owner); await Authorize(f, p, owner, r);
        await using (var db = f.Database()) await db.DietitianProfiles.Where(x => x.Id == p.Dietitian.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsVerified, false));
        using var unverified = await expert.GetAsync($"{Root}/{r.Id}/document"); await Status(unverified, 403);
        await using (var db = f.Database()) await db.DietitianProfiles.Where(x => x.Id == p.Dietitian.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsVerified, true));
        using var ended = await owner.PostAsync($"/api/v1/dietitian-relationships/{p.Relationship.Id}/end", null); await Status(ended, 200);
        using var noRelation = await expert.GetAsync($"{Root}/{r.Id}"); await Status(noRelation, 404);
        await using (var db = f.Database()) { var next = new DietitianClientRelationship(p.Client.Id, p.Dietitian.Id, DateTimeOffset.UtcNow); next.Respond(RelationshipStatus.Active, DateTimeOffset.UtcNow); db.DietitianClientRelationships.Add(next); await db.SaveChangesAsync(); }
        using var noInheritedGrant = await expert.GetAsync($"{Root}/{r.Id}"); await Status(noInheritedGrant, 403);
        using var own = await owner.GetAsync($"{Root}/{r.Id}"); await Status(own, 200);
    }

    [PostgresFact]
    public async Task StrictBodiesMultipartLimitsAndUnsupportedFutureEndpointsDoNotCreateData()
    {
        await using var f = await Host(services: s => s.PostConfigure<LabReportOptions>(o => o.UploadsPerMinute = 1000)); var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client");
        foreach (var (bytes, name, expected) in new[] { ("html"u8.ToArray(), "test.pdf", 415), ("%PDF-1.7\nbroken"u8.ToArray(), "test.pdf", 422), (LabDocumentTests.Png(), "../outside.png", 422), (LabDocumentTests.Pdf(21), "test.pdf", 422), (LabDocumentTests.EncryptedPdf(), "encrypted.pdf", 422), (new byte[LabHttp.MaxFile + 1], "large.png", 413) })
        { using var result = await owner.PostAsync(Root, Form(bytes, name)); await Status(result, expected); }
        using (var repeated = Form()) { repeated.Add(new ByteArrayContent(LabDocumentTests.Png()), "document", "other.png"); using var result = await owner.PostAsync(Root, repeated); await Status(result, 400); }
        using (var unknown = Form()) { unknown.Add(new StringContent(p.Client.Id.ToString()), "clientId"); using var result = await owner.PostAsync(Root, unknown); await Status(result, 400); }
        using (var oversized = Form()) { oversized.Add(new StringContent(new string('x', 32769)), "labName"); using var result = await owner.PostAsync(Root, oversized); await Status(result, 413); }
        using (var dates = Form()) { dates.Add(new StringContent("2026-11-29"), "collectedDate"); dates.Add(new StringContent("2026-11-29T00:00:00Z"), "collectedAt"); using var result = await owner.PostAsync(Root, dates); await Status(result, 422); }
        using var manual = await owner.PostAsJsonAsync(Root, new { clientId = p.Client.Id, results = Array.Empty<object>() }); await Status(manual, 403);
        using var injected = await owner.PostAsJsonAsync("/api/v1/consent-records", new { relationshipId = p.Relationship.Id, consentType = "lab_report_sharing", scope = "relationship", granted = true, policyVersion = LabConsentPolicy.SyntheticVersion, userId = p.Owner.Id }); await Status(injected, 400);
        using var duplicate = await owner.PostAsync("/api/v1/consent-records", new StringContent("{\"granted\":true,\"granted\":false}", Encoding.UTF8, "application/json")); await Status(duplicate, 400);
        using var invalidPolicy = await owner.PostAsJsonAsync("/api/v1/consent-records", new { relationshipId = p.Relationship.Id, consentType = "lab_report_sharing", scope = "relationship", granted = true, policyVersion = "not-published" }); await Status(invalidPolicy, 422);
        foreach (var query in new[] { "", "?page=1&pageSize=101", "?page=1&pageSize=10&page=2", "?page=2147483647&pageSize=100", "?page=1&pageSize=10&clientId=" + p.Client.Id })
        { using var result = await owner.GetAsync(Root + query); await Status(result, 400); }
        await using var db = f.Database(); Assert.Empty(await db.LabReports.ToListAsync());
    }

    [PostgresFact]
    public async Task CookieOriginCsrfAndMixedIdentityGuardsCoverNewRoutesAndOldFiveCategoriesStillRejectConsent()
    {
        await using var f = await Host(web: true); var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client"); var r = await Upload(owner);
        using var web = f.Client(); await Login(web, p.Expert.Email);
        using var noOrigin = await web.PatchAsJsonAsync($"{Root}/{r.Id}/sharing", new { relationshipId = p.Relationship.Id, isGranted = true }); await Status(noOrigin, 403);
        using var csrf = new HttpRequestMessage(HttpMethod.Patch, Permissions + "/" + Guid.NewGuid()) { Content = JsonContent.Create(new { isGranted = false }) }; csrf.Headers.Add("Origin", "https://localhost");
        using var noCsrf = await web.SendAsync(csrf); await Status(noCsrf, 400);
        web.DefaultRequestHeaders.Authorization = new("Bearer", "synthetic-invalid");
        foreach (var path in new[] { $"{Root}/{r.Id}/document", "/api/v1/consent-records?relationshipId=" + p.Relationship.Id + "&page=1&pageSize=10" })
        { using var mixed = await web.GetAsync(path.ToUpperInvariant()); await Status(mixed, 400); }
        var consent = await Consent(owner, p.Relationship.Id);
        foreach (var category in new[] { "nutrition_plans", "meal_logs", "body_measurements", "client_tasks", "water_logs" })
        {
            using var invalid = await owner.PostAsJsonAsync(Permissions, new { relationshipId = p.Relationship.Id, category, isGranted = true, consentRecordId = consent.Id }); await Status(invalid, 422);
            using var valid = await owner.PostAsJsonAsync(Permissions, new { relationshipId = p.Relationship.Id, category, isGranted = true }); await Status(valid, 201);
        }
        using var badCookieClient = f.Client(); await Login(badCookieClient, p.Expert.Email); badCookieClient.DefaultRequestHeaders.Add("X-Profile-Context", "client");
        using var wrong = await badCookieClient.GetAsync(Root + "?page=1&pageSize=10"); await Status(wrong, 403);
    }

    [PostgresFact]
    public async Task PaginationCountAndPermissionReadsUseTheSameSnapshotDuringRevocation()
    {
        var probe = new ListProbe(); await using var f = await Host(new TestScanner(), interceptor: probe); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var a = await Upload(owner); var b = await Upload(owner); await Authorize(f, p, owner, a);
        await Scan(f, b.Document!.Id); using var shared = await Share(owner, b.Id, p.Relationship.Id, true); await Status(shared, 200);
        probe.Armed = true;
        var read = expert.GetAsync($"/api/v1/dietitian/clients/{p.Client.Id}/lab-reports?page=1&pageSize=1"); await probe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var revoke = await Share(owner, a.Id, p.Relationship.Id, false); await Status(revoke, 200); probe.Release.TrySetResult();
        using var snapshot = await read; await Status(snapshot, 200); var payload = await snapshot.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, payload.GetProperty("totalCount").GetInt32()); Assert.Single(payload.GetProperty("items").EnumerateArray());
        using var fresh = await expert.GetAsync($"/api/v1/dietitian/clients/{p.Client.Id}/lab-reports?page=1&pageSize=10");
        Assert.Equal(1, (await fresh.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalCount").GetInt32());
    }

    [PostgresFact]
    public async Task MigrationPreservesExistingRowsAddsNoGrantsAndRefusesLossyDown()
    {
        await using var f = await Host();
        await using (var db = f.Database()) await db.GetService<IMigrator>().MigrateAsync("20261118230136_AddWaterLogSharingCategory");
        var p = await Seed(f); await using var database = f.Database();
        var permission = new DataSharingPermission(p.Relationship.Id, true, DateTimeOffset.UtcNow); database.DataSharingPermissions.Add(permission); await database.SaveChangesAsync();
        await database.Database.MigrateAsync(); database.ChangeTracker.Clear();
        Assert.True((await database.DataSharingPermissions.SingleAsync()).IsGranted); Assert.Empty(await database.ConsentRecords.ToListAsync());
        Assert.False(await database.DataSharingPermissions.AnyAsync(x => x.Category == "lab_reports"));
        Assert.False(database.Database.HasPendingModelChanges());
        database.DataSharingPermissions.Add(new DataSharingPermission(p.Relationship.Id, false, DateTimeOffset.UtcNow, "lab_reports")); await database.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<PostgresException>(() => database.GetService<IMigrator>().MigrateAsync("20261118230136_AddWaterLogSharingCategory"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState); Assert.Equal(2, await database.DataSharingPermissions.CountAsync());
    }

    [PostgresFact]
    public async Task WriteBoundaryRejectsCredentialsRevokedAfterAuthentication()
    {
        var probe = new WriteProbe("SELECT * FROM users");
        await using var f = await Host(new TestScanner(), interceptor: probe); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); var r = await Upload(owner); await Authorize(f, p, owner, r);
        using var initial = await Share(owner, r.Id, p.Relationship.Id, false); await Status(initial, 200);
        probe.Armed = true;
        var write = Share(owner, r.Id, p.Relationship.Id, true); await probe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await using (var db = f.Database()) await db.Users.Where(x => x.Id == p.Owner.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.CredentialsVersion, x => x.CredentialsVersion + 1));
        probe.Release.TrySetResult(); using var denied = await write; await Status(denied, 401);
        await using var database = f.Database(); Assert.False((await database.LabReportShares.SingleAsync()).IsGranted);
    }

    [PostgresFact]
    public async Task RealKestrelEnforcesMultipartEnvelopeBeforeAnyReportIsWritten()
    {
        await using var f = await Host(); var p = await Seed(f); using var bearer = Bearer(f, p.Owner, "client"); await using var db = f.Database();
        var settings = new Dictionary<string, string?>(f.Jwt.Configuration)
        {
            ["ConnectionStrings:DefaultConnection"] = db.Database.GetConnectionString(),
            ["LabReports:SyntheticDevelopmentEnabled"] = "true",
            ["LabReports:LocalStoragePath"] = Path.Combine(f.KeyRing, "lab-documents"),
            ["Auth:WebSession:Origin"] = "", ["Auth:WebSession:KeyRingPath"] = ""
        };
        await using var host = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseEnvironment("Development").ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(settings)));
        host.UseKestrel(0); using var client = host.CreateClient(); client.DefaultRequestHeaders.Authorization = bearer.DefaultRequestHeaders.Authorization;
        // Receive the early 413 before transmitting a body already known to exceed the
        // envelope limit; otherwise a mid-upload TCP close can mask it on Windows HttpClient.
        client.DefaultRequestHeaders.ExpectContinue = true;
        client.DefaultRequestHeaders.Add("X-Profile-Context", "client");
        using var form = Form(new byte[LabHttp.MaxEnvelope]); using var rejected = await client.PostAsync(Root, form); await Status(rejected, 413);
        Assert.Empty(await db.LabReports.ToListAsync()); Assert.Empty(await db.LabReportDocuments.ToListAsync());
    }

    [PostgresFact]
    public async Task UnhideAfterWaitingForClientLockStillLeavesAccessToTheCategory()
    {
        var probe = new WriteProbe("SELECT * FROM client_profiles");
        await using var f = await Host(new TestScanner(), interceptor: probe); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); var r = await Upload(owner); await Authorize(f, p, owner, r);
        using var initial = await Share(owner, r.Id, p.Relationship.Id, false); await Status(initial, 200);
        await using var db = f.Database(); await using var transaction = await db.Database.BeginTransactionAsync();
        await db.ClientProfiles.FromSqlInterpolated($"SELECT * FROM client_profiles WHERE id = {p.Client.Id} FOR UPDATE").AsNoTracking().SingleAsync();
        probe.Armed = true; var write = Share(owner, r.Id, p.Relationship.Id, true); await probe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await db.DataSharingPermissions.Where(x => x.RelationshipId == p.Relationship.Id && x.Category == "lab_reports").ExecuteUpdateAsync(s => s.SetProperty(x => x.IsGranted, false));
        await transaction.CommitAsync(); probe.Release.TrySetResult(); using var unhidden = await write; await Status(unhidden, 200);
        Assert.True((await db.LabReportShares.SingleAsync()).IsGranted);
        using var expert = Bearer(f, p.Expert, "dietitian"); using var denied = await expert.GetAsync($"{Root}/{r.Id}"); await Status(denied, 403);
    }

    [PostgresFact]
    public async Task ExpiredUncommittedFilesAreCleanedWithinTargetWhileActiveBlobsRemain()
    {
        await using var f = await Host(); var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client"); var r = await Upload(owner);
        var storage = f.Services.GetRequiredService<ILabDocumentStorage>(); var orphan = await storage.StoreAsync(LabDocumentTests.Png(), default);
        await using var db = f.Database(); var doc = await db.LabReportDocuments.SingleAsync(); var root = Path.Combine(f.KeyRing, "lab-documents");
        File.SetLastWriteTimeUtc(Path.Combine(root, orphan + ".blob"), DateTime.UtcNow.AddHours(-24));
        File.SetLastWriteTimeUtc(Path.Combine(root, doc.StorageKey + ".blob"), DateTime.UtcNow.AddHours(-24));
        var temp = Path.Combine(root, new string('c', 64) + ".part"); await File.WriteAllTextAsync(temp, "synthetic"); File.SetLastWriteTimeUtc(temp, DateTime.UtcNow.AddHours(-24));
        await using (var scope = f.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<LabDocumentMaintenance>().RunAsync(default);
        Assert.False(File.Exists(temp)); Assert.False(File.Exists(Path.Combine(root, orphan + ".blob")));
        await using var active = await storage.OpenAsync(doc.StorageKey, default); Assert.Equal(LabDocumentTests.Png().Length, active.Length);
        using var stillQuarantined = await owner.GetAsync($"{Root}/{r.Id}/document"); await Status(stillQuarantined, 409);
    }

    [PostgresFact]
    public async Task ServerRejectsConsentWithWrongPolicyHashRelationshipOrUserAndCrossClientSharing()
    {
        await using var f = await Host(new TestScanner()); var p = await Seed(f); var other = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); var r = await Upload(owner); await Scan(f, r.Document!.Id);
        var valid = await Consent(owner, p.Relationship.Id);
        await using var db = f.Database(); var original = await db.ConsentRecords.SingleAsync(x => x.Id == valid.Id);
        foreach (var kind in new[] { "policy", "relationship", "user" })
        {
            var c = new ConsentRecord { UserId = kind == "user" ? other.Owner.Id : p.Owner.Id,
                RelationshipId = kind == "relationship" ? other.Relationship.Id : p.Relationship.Id,
                PolicyVersion = original.PolicyVersion, PolicyTextHash = kind == "policy" ? "wrong-synthetic-hash" : original.PolicyTextHash, RecordedAt = DateTimeOffset.UtcNow };
            db.ConsentRecords.Add(c); await db.SaveChangesAsync(); using var invalid = await Grant(owner, p.Relationship.Id, c.Id); await Status(invalid, 422);
        }
        using var crossClient = await Share(owner, r.Id, other.Relationship.Id, false); await Status(crossClient, 404);
        using var foreign = Bearer(f, other.Owner, "client"); using var foreignWrite = await Share(foreign, r.Id, other.Relationship.Id, false); await Status(foreignWrite, 404);
        using var absent = await owner.GetAsync($"{Root}/{r.Id}/sharing?relationshipId={p.Relationship.Id}"); await Status(absent, 200);
        // No row: the report is included in the relationship-wide consent (not hidden).
        var empty = await absent.Content.ReadFromJsonAsync<LabReportShareResponse>(); Assert.Null(empty!.Id); Assert.True(empty.IsGranted); Assert.Null(empty.CreatedAt);
    }

    private static Task<RegistrationApiFactory> Host(ILabDocumentScanner? scanner = null, Action<IServiceCollection>? services = null, bool web = false,
        bool enabled = true, bool rollout = true, IInterceptor? interceptor = null) =>
        RegistrationApiFactory.CreateAsync(environment: "Development", webSessions: web, labReports: enabled, labReportSharing: rollout,
            mealLogSharing: true, bodyMeasurementSharing: true, clientTaskSharing: true, waterLogSharing: true, interceptor: interceptor,
            labServices: s =>
            {
                // Most tests must stay independent of any local developer daemon.
                s.PostConfigure<LabDocumentScannerOptions>(options => options.Enabled = false);
                if (scanner is not null) { s.RemoveAll<ILabDocumentScanner>(); s.AddSingleton<ILabDocumentScanner>(scanner); }
                services?.Invoke(s);
            });

    private static async Task<Pair> Seed(RegistrationApiFactory f, bool dual = false)
    {
        var now = DateTimeOffset.UtcNow; var hasher = new PasswordHasher<User>();
        var owner = new User(Guid.NewGuid(), Guid.NewGuid().ToString("N") + "@EXAMPLE.TEST", UserRole.Client, Password, now, hasher); var client = new ClientProfile(Guid.NewGuid(), owner, "Synthetic lab owner");
        var expert = new User(Guid.NewGuid(), Guid.NewGuid().ToString("N") + "@EXAMPLE.TEST", dual ? UserRole.Client : UserRole.Dietitian, Password, now, hasher); var profile = new DietitianProfile(expert, "Synthetic expert", "Synthetic license");
        if (dual) _ = new ClientProfile(Guid.NewGuid(), expert, "Synthetic dual client");
        await using var db = f.Database(); db.Users.AddRange(owner, expert); db.Entry(owner).Property(x => x.IsEmailVerified).CurrentValue = true; db.Entry(expert).Property(x => x.IsEmailVerified).CurrentValue = true; db.Entry(profile).Property(x => x.IsVerified).CurrentValue = true;
        var relation = new DietitianClientRelationship(client.Id, profile.Id, now); relation.Respond(RelationshipStatus.Active, now); db.DietitianClientRelationships.Add(relation);
        await db.SaveChangesAsync(); return new(owner, client, expert, profile, relation);
    }
    private static HttpClient Bearer(RegistrationApiFactory f, User user, string context)
    { var client = f.Client(false); client.DefaultRequestHeaders.Authorization = new("Bearer", new JwtAccessTokenService(Options.Create(f.Jwt.Options), TimeProvider.System).Issue(user).AccessToken); client.DefaultRequestHeaders.Add("X-Profile-Context", context); return client; }
    [PostgresFact]
    public async Task UploadsAreLimitedPerMinuteAndPerDayIncludingDeletedReports()
    {
        await using var f = await Host(services: s => s.PostConfigure<LabReportOptions>(o => { o.UploadsPerMinute = 3; o.UploadsPerDay = 2; }));
        var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client");
        var first = await Upload(owner); await Upload(owner);
        using var deleted = await owner.DeleteAsync($"{Root}/{first.Id}"); await Status(deleted, 204);
        using (var daily = await owner.PostAsync(Root, Form()))
        { await Status(daily, 429); Assert.Equal("lab_upload_daily_limit", (await daily.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetProperty("code").GetString()); }
        using (var burst = await owner.PostAsync(Root, Form())) await Status(burst, 429);
        await using var db = f.Database(); Assert.Equal(2, await db.LabReports.CountAsync());
    }

    [PostgresFact]
    public async Task ActivePdfIsRejectedAndImagesAreStoredReencoded()
    {
        await using var f = await Host(); var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client");
        using (var active = await owner.PostAsync(Root, Form(LabDocumentTests.HandPdf("/OpenAction << /S /JavaScript /JS (app.alert 1) >>"), "script.pdf")))
        { await Status(active, 422); Assert.Equal("lab_document_active_content", (await active.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetProperty("code").GetString()); }
        var hidden = "<?php synthetic(); ?>"u8.ToArray();
        using var upload = await owner.PostAsync(Root, Form(LabDocumentTests.Png().Concat(hidden).ToArray(), "photo.png")); await Status(upload, 201);
        var report = (await upload.Content.ReadFromJsonAsync<LabReportSummaryResponse>())!;
        await using var db = f.Database(); var document = await db.LabReportDocuments.SingleAsync(x => x.Id == report.Document!.Id);
        await using var scope = f.Services.CreateAsyncScope();
        await using var stored = await scope.ServiceProvider.GetRequiredService<ILabDocumentStorage>().OpenAsync(document.StorageKey, default);
        var bytes = await LabHttp.Bytes(stored, LabHttp.MaxFile, default);
        Assert.Equal(-1, bytes.AsSpan().IndexOf(hidden)); Assert.Equal(bytes.LongLength, document.SizeBytes);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant(), document.Sha256);
    }

    // Needs both the disposable test database and a real clamd (backend/compose.yaml clamav).
    [LocalClamAvPostgresFact]
    public async Task RealClamAvScanReleasesTheUploadToTheConsentedDietitian()
    {
        await using var f = await Host(ClamAvScannerTests.LocalScanner()); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var consent = await Consent(owner, p.Relationship.Id); using var grant = await Grant(owner, p.Relationship.Id, consent.Id); await Status(grant, 201);
        var report = await Upload(owner);
        using (var quarantined = await expert.GetAsync($"{Root}/{report.Id}")) await Status(quarantined, 403);
        await Scan(f, report.Document!.Id);
        await using (var db = f.Database()) Assert.Equal("clean", (await db.LabReportDocuments.SingleAsync()).Status);
        using var visible = await expert.GetAsync($"{Root}/{report.Id}"); await Status(visible, 200);
    }

    private static MultipartFormDataContent Form(byte[]? bytes = null, string name = "synthetic-original.bin")
    { var form = new MultipartFormDataContent(); var file = new ByteArrayContent(bytes ?? LabDocumentTests.Png()); file.Headers.ContentType = new("application/octet-stream"); form.Add(file, "document", name); return form; }
    private static async Task<LabReportSummaryResponse> Upload(HttpClient owner, Dictionary<string, string>? fields = null)
    {
        using var form = Form(); if (fields is not null) foreach (var (key, value) in fields) form.Add(new StringContent(value), key);
        using var result = await owner.PostAsync(Root, form); await Status(result, 201); Assert.NotNull(result.Headers.Location);
        return (await result.Content.ReadFromJsonAsync<LabReportSummaryResponse>())!;
    }
    private static async Task<ConsentRecordResponse> Consent(HttpClient owner, Guid relationship)
    {
        using var result = await owner.PostAsJsonAsync("/api/v1/consent-records", new { relationshipId = relationship, consentType = "lab_report_sharing", scope = "relationship", granted = true, policyVersion = LabConsentPolicy.SyntheticVersion });
        await Status(result, 201); return (await result.Content.ReadFromJsonAsync<ConsentRecordResponse>())!;
    }
    private static Task<HttpResponseMessage> Grant(HttpClient owner, Guid relationship, Guid consent) => owner.PostAsJsonAsync(Permissions, new { relationshipId = relationship, category = "lab_reports", isGranted = true, consentRecordId = consent });
    private static Task<HttpResponseMessage> Share(HttpClient owner, Guid report, Guid relationship, bool granted) => owner.PatchAsJsonAsync($"{Root}/{report}/sharing", new { relationshipId = relationship, isGranted = granted });
    private static async Task Authorize(RegistrationApiFactory f, Pair p, HttpClient owner, LabReportSummaryResponse r)
    { await Scan(f, r.Document!.Id); var consent = await Consent(owner, p.Relationship.Id); using var grant = await Grant(owner, p.Relationship.Id, consent.Id); await Status(grant, 201); using var share = await Share(owner, r.Id, p.Relationship.Id, true); await Status(share, 200); }
    private static async Task Scan(RegistrationApiFactory f, Guid doc)
    { await using var scope = f.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<LabDocumentMaintenance>().ScanAsync(doc, default); }
    private static async Task Login(HttpClient web, string email, string? recovery = null)
    {
        var csrf = await web.GetFromJsonAsync<JsonElement>("/api/v1/auth/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Post, recovery is null ? "/api/v1/auth/web-session" : "/api/v1/auth/admin-web-session")
        { Content = recovery is null ? JsonContent.Create(new { email, password = Password }) : JsonContent.Create(new { email, password = Password, mfaCode = recovery }) };
        request.Headers.Add("Origin", "https://localhost"); request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("requestToken").GetString());
        using var result = await web.SendAsync(request); await Status(result, 200);
    }
    private static async Task Status(HttpResponseMessage response, int status)
    {
        var text = response.Content.Headers.ContentType?.MediaType is "application/json" ? await response.Content.ReadAsStringAsync() : "binary";
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {text}");
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        if (status >= 400) { var json = JsonSerializer.Deserialize<JsonElement>(text); Assert.True(json.TryGetProperty("error", out _)); Assert.True(json.TryGetProperty("requestId", out _)); }
    }
    private sealed class TestScanner : ILabDocumentScanner
    {
        internal bool Ready;
        public Task<bool> IsReadyAsync(CancellationToken token) => Task.FromResult(Ready);
        internal LabDocumentScanResult Outcome = LabDocumentScanResult.Clean;
        internal bool Pause, Throw;
        internal TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<LabDocumentScanResult> ScanAsync(Stream content, CancellationToken token)
        { if (Throw) throw new IOException("Synthetic scan outage"); if (Pause) { Entered.TrySetResult(); await Release.Task.WaitAsync(TimeSpan.FromSeconds(10), token); } return Outcome; }
    }
    private sealed class FailingDeleteStorage : ILabDocumentStorage
    {
        internal bool ReadyForRealData;
        public Task<bool> IsReadyForRealDataAsync(CancellationToken token) => Task.FromResult(ReadyForRealData);
        internal ILabDocumentStorage Inner = null!; internal bool Fail;
        public Task<string> StoreAsync(byte[] bytes, CancellationToken token) => Inner.StoreAsync(bytes, token);
        public Task<Stream> OpenAsync(string key, CancellationToken token) => Inner.OpenAsync(key, token);
        public Task DeleteAsync(string key, CancellationToken token) => Fail ? Task.FromException(new IOException("Synthetic cleanup failure")) : Inner.DeleteAsync(key, token);
        public Task SweepTemporaryAsync(DateTimeOffset now, CancellationToken token) => Inner.SweepTemporaryAsync(now, token);
    }
    private sealed class ListProbe : DbCommandInterceptor
    {
        internal bool Armed;
        internal TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { if (Armed && command.CommandText.Contains("FROM lab_reports") && command.CommandText.Contains("count(*)")) { Armed = false; Entered.TrySetResult(); await Release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken); } return result; }
    }
    private sealed class WriteProbe(string query) : DbCommandInterceptor
    {
        internal bool Armed;
        internal TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { if (Armed && command.CommandText.Contains(query) && command.CommandText.Contains("FOR UPDATE")) { Armed = false; Entered.TrySetResult(); await Release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken); } return result; }
    }
}
