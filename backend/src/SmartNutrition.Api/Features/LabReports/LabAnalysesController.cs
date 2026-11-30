using System.Data;
using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

[ApiController, Route("api/v1/lab-reports/{id:guid}")]
[Authorize(AuthenticationSchemes = WebSessionAuthentication.AccountScheme, Roles = "client,dietitian")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LabAnalysesController(AppDbContext database, LabReportAccess access, LabAnalysisService analyses) : ControllerBase
{
    private async Task<ProfileIdentity> Expert(CancellationToken token)
    {
        var actor = await access.Actor(HttpContext, token);
        if (actor.Role != Models.UserRole.Dietitian || !actor.IsDietitianVerified) throw new ResourceOperationException(403);
        return actor;
    }

    [HttpPost("analyses"), Consumes("application/json"), RequestSizeLimit(4096), ProducesResponseType<LabProcessingResponse>(202)]
    public async Task<IActionResult> Start(Guid id, CancellationToken token)
    {
        LabHttp.Query(Request);
        var actor = await Expert(token);
        if (!await WebSessionAuthentication.ValidMutationAsync(HttpContext)) throw new ResourceOperationException(400);
        var input = await LabHttp.Body<StartLabAnalysisRequest>(Request, token);
        if (input.ExpectedVersionNumber < 1) throw new ResourceOperationException(422);
        var job = await analyses.StartAsync(actor, id, input.ExpectedVersionNumber, token);
        return Accepted($"/api/v1/lab-reports/{id}/analyses/{job.Id}", LabProcessingResponse.From(job));
    }

    [HttpGet("analyses/{analysisId:guid}"), ProducesResponseType<LabProcessingResponse>(200)]
    public async Task<IActionResult> Analysis(Guid id, Guid analysisId, CancellationToken token)
    {
        LabHttp.Query(Request); LabHttp.NoBody(Request);
        await using var tx = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var actor = await Expert(token); var report = await access.Report(actor, id, token);
        var relationship = await access.ExpertRelationship(actor, report.ClientId, token);
        var job = await database.LabProcessingJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == analysisId && x.LabReportId == id && x.RelationshipId == relationship, token)
            ?? throw new ResourceOperationException(404);
        return Ok(LabProcessingResponse.From(job));
    }

    [HttpGet("results"), ProducesResponseType<PagedResponse<LabResultResponse>>(200)]
    public async Task<IActionResult> Results(Guid id, CancellationToken token)
    {
        LabHttp.Query(Request, "page", "pageSize", "versionNumber"); LabHttp.NoBody(Request); var page = LabHttp.Page(Request);
        if (!int.TryParse(Request.Query["versionNumber"], NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1) throw new ResourceOperationException(400);
        await using var tx = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var report = await access.Report(await Expert(token), id, token);
        if (report.VersionNumber != version) throw new ResourceOperationException(409);
        var query = database.LabResults.AsNoTracking().Where(x => x.LabReportId == id);
        var count = await query.CountAsync(token);
        var rows = await query.OrderBy(x => x.Position).ThenBy(x => x.Id).Skip((page.Page - 1) * page.Size).Take(page.Size).ToListAsync(token);
        return Ok(new PagedResponse<LabResultResponse>(rows.Select(LabResultResponse.From).ToArray(), count));
    }

    [HttpGet("versions"), ProducesResponseType<PagedResponse<LabReportVersionInfo>>(200)]
    public async Task<IActionResult> Versions(Guid id, CancellationToken token)
    {
        LabHttp.Query(Request, "page", "pageSize"); LabHttp.NoBody(Request); var page = LabHttp.Page(Request);
        await using var tx = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        await access.Report(await Expert(token), id, token);
        var query = database.LabReportVersions.AsNoTracking().Where(x => x.LabReportId == id);
        var count = await query.CountAsync(token);
        var rows = await query.OrderByDescending(x => x.VersionNumber).ThenBy(x => x.Id).Skip((page.Page - 1) * page.Size).Take(page.Size).ToListAsync(token);
        return Ok(new PagedResponse<LabReportVersionInfo>(rows.Select(LabReportVersionInfo.From).ToArray(), count));
    }

    [HttpGet("versions/{versionId:guid}"), ProducesResponseType<LabReportVersionResponse>(200)]
    public async Task<IActionResult> Version(Guid id, Guid versionId, CancellationToken token)
    {
        LabHttp.Query(Request); LabHttp.NoBody(Request);
        await using var tx = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        await access.Report(await Expert(token), id, token);
        var row = await database.LabReportVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == versionId && x.LabReportId == id, token)
            ?? throw new ResourceOperationException(404);
        return Ok(LabReportVersionResponse.From(row));
    }
}
