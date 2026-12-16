using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

[ApiController, Route("api/v1/lab-reports")]
[Authorize(AuthenticationSchemes = WebSessionAuthentication.AccountScheme, Roles = "client,dietitian")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LabReviewsController(AppDbContext database, LabReportAccess access, LabReportAvailability availability, TimeProvider clock) : ControllerBase
{
    private async Task<ProfileIdentity> Expert(CancellationToken token, bool mutation = false)
    {
        var actor = await access.Actor(HttpContext, token);
        if (actor.Role != Models.UserRole.Dietitian || !actor.IsDietitianVerified) throw new ResourceOperationException(403);
        if (mutation && !await WebSessionAuthentication.ValidMutationAsync(HttpContext)) throw new ResourceOperationException(400);
        return actor;
    }
    private static void Expected(int number) { if (number < 1) throw new ResourceOperationException(422); }
    private static void Current(LabReport report, int number)
    { if (report.VersionNumber != number) throw new ResourceOperationException(409); }
    private Task<LabReportVersion> Version(LabReport report, CancellationToken token) => database.LabReportVersions
        .SingleAsync(x => x.LabReportId == report.Id && x.VersionNumber == report.VersionNumber, token);
    private Task<LabReportVerification?> Verification(Guid version, CancellationToken token) => database.LabReportVerifications
        .SingleOrDefaultAsync(x => x.LabReportVersionId == version, token);
    private static void OwnVerification(LabReportVerification v, ProfileIdentity actor, Guid relationship)
    {
        if (v.RelationshipId != relationship || v.DietitianId != actor.DietitianId || v.VerifiedByUserId != actor.UserId)
            throw new ResourceOperationException(409);
    }

    [HttpPost, Consumes("application/json"), RequestSizeLimit(LabHttp.MaxJson), ProducesResponseType<LabReportSummaryResponse>(201)]
    public async Task<IActionResult> Create(CancellationToken token)
    {
        LabHttp.Query(Request); var actor = await Expert(token, mutation: true);
        var input = await LabHttp.Body<CreateManualLabReportRequest>(Request, token, LabHttp.MaxJson);
        if (input.ClientId == Guid.Empty || input.Results is null || input.Results.Length is < 1 or > 1000) throw new ResourceOperationException(422);
        await availability.RequireWriteAsync(token, sharing: true);
        await using var tx = await database.Database.BeginTransactionAsync(token);
        var relationship = await access.LockExpertClient(actor, input.ClientId, token);
        await access.RequireGrant(relationship, input.ClientId, token); // The current text includes the manual purpose.
        var now = RecordTime.Normalize(clock.GetUtcNow());
        var report = new LabReport { ClientId = input.ClientId, CreatedByUserId = actor.UserId, Source = "manual", CreatedAt = now, UpdatedAt = now };
        LabReviewContent.Metadata(report, input.LabName, input.CollectedAt, input.CollectedDate);
        var rows = new List<LabResult>();
        foreach (var result in input.Results)
        {
            if (result is null) throw new ResourceOperationException(400);
            var row = new LabResult { LabReportId = report.Id, Position = rows.Count, Source = "manual" };
            LabReviewContent.Apply(row, result, creating: true); rows.Add(row);
        }
        database.LabReports.Add(report); database.LabResults.AddRange(rows);
        database.LabReportVersions.Add(new LabReportVersion { LabReportId = report.Id, VersionNumber = 1, RecordedByUserId = actor.UserId,
            CreatedAt = now, Reason = "manual_created", SnapshotJson = LabReviewContent.Snapshot(report, rows) });
        database.LabReportShares.Add(new LabReportShare { LabReportId = report.Id, RelationshipId = relationship, IsGranted = true, CreatedAt = now, UpdatedAt = now });
        await database.SaveChangesAsync(token); await tx.CommitAsync(token);
        return Created($"/api/v1/lab-reports/{report.Id}", LabReportSummaryResponse.From(report));
    }

    [HttpPatch("{id:guid}"), Consumes("application/json"), RequestSizeLimit(LabHttp.MaxJson), ProducesResponseType<LabReportSummaryResponse>(200)]
    public async Task<IActionResult> Patch(Guid id, CancellationToken token)
    {
        LabHttp.Query(Request); var actor = await Expert(token, mutation: true);
        var input = await LabHttp.Body<PatchLabReportRequest>(Request, token, LabHttp.MaxJson); Expected(input.ExpectedVersionNumber);
        await using var tx = await database.Database.BeginTransactionAsync(token);
        var report = await access.LockExpertReport(actor, id, token); Current(report, input.ExpectedVersionNumber);
        var rows = await database.LabResults.Where(x => x.LabReportId == id).OrderBy(x => x.Position).ToListAsync(token);
        var before = LabReviewContent.Snapshot(report, rows);
        LabReviewContent.Patch(report, rows, input);
        var after = LabReviewContent.Snapshot(report, rows);
        using var beforeJson = JsonDocument.Parse(before);
        using var afterJson = JsonDocument.Parse(after);
        if (!JsonElement.DeepEquals(beforeJson.RootElement, afterJson.RootElement))
        {
            if (report.VersionNumber == int.MaxValue) throw new ResourceOperationException(409);
            report.VersionNumber++; report.UpdatedAt = RecordTime.Normalize(clock.GetUtcNow());
            database.LabResults.AddRange(rows.Where(x => database.Entry(x).State == EntityState.Detached));
            database.LabReportVersions.Add(new LabReportVersion { LabReportId = id, VersionNumber = report.VersionNumber,
                RecordedByUserId = actor.UserId, CreatedAt = report.UpdatedAt, Reason = input.Reason!, SnapshotJson = after });
            await database.SaveChangesAsync(token);
        }
        report.Document = await database.LabReportDocuments.AsNoTracking().SingleOrDefaultAsync(x => x.LabReportId == id, token);
        var result = (await LabReportMetadata.Read(database, new[] { report }, token))[0];
        await tx.CommitAsync(token); return Ok(result);
    }

    [HttpPost("{id:guid}/verifications"), Consumes("application/json"), RequestSizeLimit(4096), ProducesResponseType<LabReportVerificationResponse>(201), ProducesResponseType<LabReportVerificationResponse>(200)]
    public async Task<IActionResult> Verify(Guid id, CancellationToken token)
    {
        LabHttp.Query(Request); var actor = await Expert(token, mutation: true);
        var input = await LabHttp.Body<VerifyLabReportRequest>(Request, token); Expected(input.ExpectedVersionNumber);
        await using var tx = await database.Database.BeginTransactionAsync(token);
        var report = await access.LockExpertReport(actor, id, token); Current(report, input.ExpectedVersionNumber);
        var relationship = await access.ExpertRelationship(actor, report.ClientId, token);
        var version = await Version(report, token); var existing = await Verification(version.Id, token);
        if (existing is not null)
        {
            OwnVerification(existing, actor, relationship);
            await tx.CommitAsync(token); return Ok(LabReportVerificationResponse.From(existing, version));
        }
        var rows = await database.LabResults.AsNoTracking().Where(x => x.LabReportId == id).OrderBy(x => x.Position).ToListAsync(token);
        foreach (var row in rows) LabReviewContent.ValidateReview(row);
        if (rows.Any(x => x.ReviewStatus == "pending_review") || !rows.Any(x => x.ReviewStatus == "accepted")) throw new ResourceOperationException(422);
        var consent = await database.DataSharingPermissions.Where(x => x.RelationshipId == relationship && x.Category == "lab_reports" && x.IsGranted)
            .Select(x => x.ConsentRecordId).SingleAsync(token) ?? throw new ResourceOperationException(403);
        var document = await database.LabReportDocuments.AsNoTracking().SingleOrDefaultAsync(x => x.LabReportId == id, token);
        var verification = new LabReportVerification { LabReportVersionId = version.Id, VerifiedByUserId = actor.UserId, DietitianId = actor.DietitianId!.Value,
            RelationshipId = relationship, ConsentRecordId = consent, DocumentSha256 = document?.Sha256, CreatedAt = RecordTime.Normalize(clock.GetUtcNow()) };
        var rules = new LabReferenceRules();
        var comparisons = rows.Select(x => rules.Compare(x, LabAnalyteUnits.Matches(x))).ToArray();
        // A newer reference registry must not reinterpret a frozen content version
        // while verifying it. Re-review creates the explicit updated snapshot first.
        if (rows.Where((row, index) => row.Flag != comparisons[index].Flag ||
            !JsonSerializer.Deserialize<string[]>(row.WarningsJson, LabHttp.Json)!.SequenceEqual(comparisons[index].Warnings)).Any())
            throw new ResourceOperationException(409);
        var insight = rules.CreateInsight(version, verification, report.VersionNumber, relationship, actor.UserId, comparisons, verification.CreatedAt);
        database.LabReportVerifications.Add(verification); database.LabInsights.Add(insight);
        await database.SaveChangesAsync(token); await tx.CommitAsync(token);
        return Created($"/api/v1/lab-reports/{id}/verifications", LabReportVerificationResponse.From(verification, version));
    }

    [HttpPost("{id:guid}/insights"), Consumes("application/json"), RequestSizeLimit(LabHttp.MaxJson), ProducesResponseType<LabInsightResponse>(201)]
    public async Task<IActionResult> Note(Guid id, CancellationToken token)
    {
        LabHttp.Query(Request); var actor = await Expert(token, mutation: true);
        var input = await LabHttp.Body<CreateLabInsightRequest>(Request, token, LabHttp.MaxJson); Expected(input.ExpectedVersionNumber);
        LabReviewContent.Required(input.Summary, 8000);
        await using var tx = await database.Database.BeginTransactionAsync(token);
        var report = await access.LockExpertReport(actor, id, token); Current(report, input.ExpectedVersionNumber);
        var relationship = await access.ExpertRelationship(actor, report.ClientId, token); var version = await Version(report, token);
        var verification = await Verification(version.Id, token) ?? throw new ResourceOperationException(409);
        OwnVerification(verification, actor, relationship);
        var insight = new LabInsight { LabReportVersionId = version.Id, RelationshipId = relationship, AuthorUserId = actor.UserId,
            CreatedAt = RecordTime.Normalize(clock.GetUtcNow()), Summary = input.Summary! };
        database.LabInsights.Add(insight); await database.SaveChangesAsync(token); await tx.CommitAsync(token);
        return Created($"/api/v1/lab-reports/{id}/insights", LabInsightResponse.From(insight, version));
    }

    [HttpGet("{id:guid}/insights"), ProducesResponseType<PagedResponse<LabInsightResponse>>(200)]
    public async Task<IActionResult> Notes(Guid id, CancellationToken token)
    {
        LabHttp.Query(Request, "page", "pageSize", "versionNumber"); LabHttp.NoBody(Request); var page = LabHttp.Page(Request);
        if (!int.TryParse(Request.Query["versionNumber"], NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1) throw new ResourceOperationException(400);
        await using var tx = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var actor = await Expert(token); var report = await access.Report(actor, id, token);
        var relationship = await access.ExpertRelationship(actor, report.ClientId, token);
        var version = await database.LabReportVersions.AsNoTracking().SingleOrDefaultAsync(x => x.LabReportId == id && x.VersionNumber == number, token)
            ?? throw new ResourceOperationException(404);
        var query = database.LabInsights.AsNoTracking().Where(x => x.LabReportVersionId == version.Id && x.RelationshipId == relationship);
        var count = await query.CountAsync(token);
        var rows = await query.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Skip((page.Page - 1) * page.Size).Take(page.Size).ToListAsync(token);
        return Ok(new PagedResponse<LabInsightResponse>(rows.Select(x => LabInsightResponse.From(x, version)).ToArray(), count));
    }
}
