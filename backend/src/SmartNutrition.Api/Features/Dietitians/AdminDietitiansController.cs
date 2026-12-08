using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Infrastructure;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Features.Dietitians;

public sealed class RejectDietitianRequest
{
    [JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)] public string? Reason { get; init; }
}

[ApiController, Route("api/v1/admin/dietitians")]
[Authorize(AuthenticationSchemes = WebSessionAuthentication.Scheme, Roles = "admin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminDietitiansController(AppDbContext database, IAntiforgery antiforgery,
    WebSessionService sessions, TimeProvider clock) : ControllerBase
{
    private bool HasBody => HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true;

    [HttpGet]
    [ProducesResponseType<PagedResponse<DietitianReviewItem>>(200)]
    public async Task<IActionResult> List([FromQuery, BindRequired] bool isVerified, [FromQuery, BindRequired] int page,
        [FromQuery, BindRequired] int pageSize, CancellationToken cancellationToken)
    {
        if (HasBody || Request.Query.Keys.Any(key => key is not ("isVerified" or "page" or "pageSize")) ||
            !DietitiansController.ValidPage(page, pageSize)) return BadRequest(ApiErrors.Create(HttpContext, 400));
        // Rejected applications leave the pending queue.
        var query = database.DietitianProfiles.AsNoTracking().Where(x => x.IsVerified == isVerified && x.User.Role != UserRole.Admin &&
            !database.DietitianApplicationRejections.Any(r => r.DietitianProfileId == x.Id));
        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderBy(x => x.DisplayName).ThenBy(x => x.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new DietitianReviewItem(x.Id, x.DisplayName, x.LicenseInfo, x.IsVerified)).ToListAsync(cancellationToken);
        return Ok(new PagedResponse<DietitianReviewItem>(items, total));
    }

    [HttpPost("{dietitianId:guid}/verify")]
    [ProducesResponseType<DietitianStatusResponse>(200)]
    public Task<IActionResult> Verify(Guid dietitianId, CancellationToken cancellationToken) =>
        HasBody || Request.Query.Count != 0 ? Task.FromResult<IActionResult>(BadRequest(ApiErrors.Create(HttpContext, 400)))
            : Review(dietitianId, null, cancellationToken);

    [HttpPost("{dietitianId:guid}/reject"), Consumes("application/json"), RequestSizeLimit(4096)]
    [ProducesResponseType<DietitianStatusResponse>(200)]
    public Task<IActionResult> Reject(Guid dietitianId, RejectDietitianRequest request, CancellationToken cancellationToken) =>
        Request.Query.Count != 0 || !DietitianProfile.ValidText(request.Reason, 1000)
            ? Task.FromResult<IActionResult>(BadRequest(ApiErrors.Create(HttpContext, 400)))
            : Review(dietitianId, request.Reason!.Trim(), cancellationToken);

    // reason null = approve, otherwise reject. A decided application cannot be flipped.
    private async Task<IActionResult> Review(Guid dietitianId, string? reason, CancellationToken cancellationToken)
    {
        try { await antiforgery.ValidateRequestAsync(HttpContext); }
        catch (AntiforgeryValidationException) { return BadRequest(ApiErrors.Create(HttpContext, 400)); }
        if (!WebSessionService.TryIdentity(User, out var adminId, out _, out var role) || role != UserRole.Admin)
            return Forbid(WebSessionAuthentication.Scheme);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        // Hold the actor's security lock through the administrative write.
        await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE id = {adminId} FOR UPDATE")
            .AsNoTracking().ToListAsync(cancellationToken);
        if (!await sessions.ValidateAsync(User, cancellationToken)) return Unauthorized(ApiErrors.Create(HttpContext, 401));
        var targetUserId = await database.DietitianProfiles.Where(x => x.Id == dietitianId)
            .Select(x => (Guid?)x.UserId).SingleOrDefaultAsync(cancellationToken);
        if (targetUserId is null) return NotFound(ApiErrors.Create(HttpContext, 404));
        var target = await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE id = {targetUserId.Value} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (target is null || target.Role is not (UserRole.Client or UserRole.Dietitian)) return NotFound(ApiErrors.Create(HttpContext, 404));
        if (!target.IsEmailVerified) return Conflict(ApiErrors.Create(HttpContext, 409));
        var profile = await database.DietitianProfiles.FromSqlInterpolated($"SELECT * FROM dietitian_profiles WHERE id = {dietitianId} FOR UPDATE")
            .AsNoTracking().SingleAsync(cancellationToken);
        var rejection = await database.DietitianApplicationRejections.AsNoTracking().SingleOrDefaultAsync(x => x.DietitianProfileId == profile.Id, cancellationToken);
        if (reason is null ? rejection is not null : profile.IsVerified) return Conflict(ApiErrors.Create(HttpContext, 409));
        if (reason is null && !profile.IsVerified)
        {
            await database.DietitianProfiles.Where(x => x.Id == profile.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.IsVerified, true), cancellationToken);
            database.AuditEvents.Add(new AuditEvent(adminId, profile.Id, clock.GetUtcNow()));
            await database.SaveChangesAsync(cancellationToken);
        }
        else if (reason is not null && rejection is null)
        {
            var now = clock.GetUtcNow();
            rejection = new DietitianApplicationRejection(profile.Id, adminId, reason, now);
            database.DietitianApplicationRejections.Add(rejection);
            database.AuditEvents.Add(new AuditEvent(adminId, profile.Id, now, "dietitian_rejected"));
            await database.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return Ok(new DietitianStatusResponse(profile.Id, profile.DisplayName, reason is null, rejection?.Reason));
    }
}
