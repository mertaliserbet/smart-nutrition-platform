using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

[ApiController, Route("api/v1/consent-records")]
[Authorize(AuthenticationSchemes = WebSessionAuthentication.AccountScheme, Roles = "client,dietitian")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ConsentRecordsController(AppDbContext database, LabReportAccess access, LabConsentPolicy policy,
    LabReportAvailability availability, TimeProvider clock) : ControllerBase
{
    [HttpGet("policy"), ProducesResponseType<LabReportCapabilitiesResponse>(200)]
    public async Task<IActionResult> Policy(CancellationToken token)
    {
        LabHttp.Query(Request); LabHttp.NoBody(Request);
        await access.Actor(HttpContext, token, ownerOnly: true);
        return Ok(await availability.ReadAsync(token));
    }

    [HttpPost, Consumes("application/json"), RequestSizeLimit(4096), ProducesResponseType<ConsentRecordResponse>(201)]
    public async Task<IActionResult> Create(CancellationToken token)
    {
        LabHttp.Query(Request); var actor = await access.Actor(HttpContext, token, ownerOnly: true);
        var request = await LabHttp.Body<CreateConsentRecordRequest>(Request, token);
        await availability.RequireWriteAsync(token);
        var textHash = policy.Validate(request, Request.Headers.IfMatch);
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await access.LockOwner(actor, token); await access.OwnRelationship(actor, request.RelationshipId, token, active: true);
        var row = new ConsentRecord { UserId = actor.UserId, RelationshipId = request.RelationshipId, PolicyVersion = request.PolicyVersion!,
            PolicyTextHash = textHash, RecordedAt = RecordTime.Normalize(clock.GetUtcNow()) };
        database.ConsentRecords.Add(row); await database.SaveChangesAsync(token); await transaction.CommitAsync(token);
        return Created($"/api/v1/consent-records/{row.Id}", ConsentRecordResponse.From(row));
    }
    [HttpGet, ProducesResponseType<PagedResponse<ConsentRecordResponse>>(200)]
    public async Task<IActionResult> List(CancellationToken token)
    {
        LabHttp.Query(Request, "relationshipId", "page", "pageSize"); LabHttp.NoBody(Request);
        var relationship = LabHttp.Relationship(Request); var page = LabHttp.Page(Request);
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var actor = await access.Actor(HttpContext, token, ownerOnly: true); await access.OwnRelationship(actor, relationship, token);
        var query = database.ConsentRecords.AsNoTracking().Where(x => x.UserId == actor.UserId && x.RelationshipId == relationship);
        var count = await query.CountAsync(token);
        var rows = await query.OrderByDescending(x => x.RecordedAt).ThenBy(x => x.Id).Skip((page.Page - 1) * page.Size).Take(page.Size).ToListAsync(token);
        return Ok(new PagedResponse<ConsentRecordResponse>(rows.Select(ConsentRecordResponse.From).ToArray(), count));
    }
    [HttpPost("{consentRecordId:guid}/withdraw"), ProducesResponseType(204)]
    public async Task<IActionResult> Withdraw(Guid consentRecordId, CancellationToken token)
    {
        LabHttp.Query(Request); LabHttp.NoBody(Request); var actor = await access.Actor(HttpContext, token, ownerOnly: true);
        await using var transaction = await database.Database.BeginTransactionAsync(token); await access.LockOwner(actor, token);
        var row = await database.ConsentRecords.SingleOrDefaultAsync(x => x.Id == consentRecordId && x.UserId == actor.UserId, token)
            ?? throw new ResourceOperationException(404);
        await access.OwnRelationship(actor, row.RelationshipId, token);
        var now = RecordTime.Normalize(clock.GetUtcNow()); row.WithdrawnAt ??= now;
        // The old acceptance and its FK remain evidence; withdrawal never rewrites granted.
        await database.DataSharingPermissions.Where(x => x.Category == "lab_reports" && x.ConsentRecordId == row.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsGranted, false).SetProperty(x => x.UpdatedAt, now), token);
        await LabAnalysisService.CancelAsync(database.LabProcessingJobs.Where(x => x.ConsentRecordId == row.Id), now, token);
        await database.SaveChangesAsync(token); await transaction.CommitAsync(token); return NoContent();
    }
}
