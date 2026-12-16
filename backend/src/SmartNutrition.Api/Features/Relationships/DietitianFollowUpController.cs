using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.ClientTasks;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Features.LabReports;
using SmartNutrition.Api.Features.MealLogs;
using SmartNutrition.Api.Features.NutritionPlans;
using SmartNutrition.Api.Features.WaterLogs;
using SmartNutrition.Api.Infrastructure;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Features.Relationships;

public sealed record FollowUpClient(Guid Id, string DisplayName);
public sealed record FollowUpGroup(int Count, IReadOnlyList<FollowUpClient> Clients);
public sealed record DietitianOverviewResponse(FollowUpGroup NoMealToday, FollowUpGroup OverdueTasks, FollowUpGroup RecentLabReports, FollowUpGroup NoActivePlan);
public sealed record MealReviewItem(Guid ClientId, string ClientDisplayName, MealLogResponse Meal);

[ApiController, Route("api/v1/dietitian")]
[Authorize(AuthenticationSchemes = WebSessionAuthentication.AccountScheme, Roles = "client,dietitian")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DietitianFollowUpController(AppDbContext database, RelationshipAccessService access, LabReportAccess labs, TimeProvider clock) : ControllerBase
{
    internal const int ReviewWindowDays = 14, RecentLabDays = 7, PreviewSize = 5;
    private bool BadQuery(params string[] keys) => HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true ||
        Request.Query.Keys.Any(x => !keys.Contains(x)) || Request.Query.Any(x => x.Value.Count != 1);
    private async Task<ProfileIdentity> Actor(CancellationToken token)
    {
        var actor = await access.RequireAsync(User, token, Request, asDietitian: true);
        if (actor.DietitianId is null || !actor.IsDietitianVerified) throw new ResourceOperationException(403);
        return actor;
    }

    // Shared meals from the last 14 days that this dietitian has not commented on yet, newest first.
    [HttpGet("meal-review-queue"), ProducesResponseType<PagedResponse<MealReviewItem>>(200)]
    public async Task<IActionResult> MealReviewQueue([FromQuery, BindRequired] int page, [FromQuery, BindRequired] int pageSize, CancellationToken token)
    {
        if (BadQuery("page", "pageSize") || !DietitiansController.ValidPage(page, pageSize) || pageSize > 100) return BadRequest(ApiErrors.Create(HttpContext, 400));
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var actor = await Actor(token);
        var since = clock.GetUtcNow().AddDays(-ReviewWindowDays).ToUniversalTime();
        var clients = DietitianClientsController.ActiveClients(database, actor.DietitianId!.Value, "meal_logs");
        var query = database.MealLogs.AsNoTracking().Where(x => x.ConsumedAt >= since && clients.Any(c => c.Id == x.ClientId) &&
            !database.MealLogComments.Any(c => c.MealLogId == x.Id && c.AuthorUserId == actor.UserId));
        var total = await query.CountAsync(token);
        var rows = await query.OrderByDescending(x => x.ConsumedAt).ThenBy(x => x.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Include(x => x.Items.OrderBy(item => EF.Property<int>(item, "Position"))).ToListAsync(token);
        var ids = rows.Select(x => x.ClientId).Distinct().ToArray();
        var names = await database.ClientProfiles.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.DisplayName, token);
        await transaction.CommitAsync(token);
        return Ok(new PagedResponse<MealReviewItem>(rows.Select(x => new MealReviewItem(x.ClientId, names[x.ClientId], MealLogResponse.From(x))).ToArray(), total));
    }

    // Each group only counts clients who share the data it reads.
    [HttpGet("overview"), ProducesResponseType<DietitianOverviewResponse>(200)]
    public async Task<IActionResult> Overview([FromQuery, BindRequired] string timeZone, CancellationToken token)
    {
        if (BadQuery("timeZone")) return BadRequest(ApiErrors.Create(HttpContext, 400));
        var now = clock.GetUtcNow().ToUniversalTime(); var today = WaterLogCalendar.Today(now, timeZone);
        var (from, to) = (today.From.ToUniversalTime(), today.To.ToUniversalTime()); var labsSince = now.AddDays(-RecentLabDays);
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var actor = await Actor(token); var dietitianId = actor.DietitianId!.Value;
        IQueryable<ClientProfile> Shared(string category) => DietitianClientsController.ActiveClients(database, dietitianId, category);
        var labRelationships = labs.GrantedRelationshipIds();
        async Task<FollowUpGroup> Group(IQueryable<ClientProfile> query) => new(await query.CountAsync(token),
            await query.OrderBy(x => x.DisplayName).ThenBy(x => x.Id).Take(PreviewSize).Select(x => new FollowUpClient(x.Id, x.DisplayName)).ToListAsync(token));
        var response = new DietitianOverviewResponse(
            await Group(Shared("meal_logs").Where(c => !database.MealLogs.Any(m => m.ClientId == c.Id && m.ConsumedAt >= from && m.ConsumedAt < to))),
            await Group(Shared("client_tasks").Where(c => database.ClientTasks.Any(t => t.ClientId == c.Id && t.DietitianId == dietitianId &&
                (t.Status == ClientTaskStatus.Pending || t.Status == ClientTaskStatus.InProgress) && t.DueAt < now))),
            await Group(DietitianClientsController.ActiveClients(database, dietitianId).Where(c => database.DietitianClientRelationships.Any(r =>
                r.ClientId == c.Id && r.DietitianId == dietitianId && r.Status == RelationshipStatus.Active && labRelationships.Contains(r.Id) &&
                database.LabReports.Any(l => l.ClientId == c.Id && l.DeletedAt == null && l.CreatedAt >= labsSince &&
                    !database.LabReportShares.Any(s => s.LabReportId == l.Id && s.RelationshipId == r.Id && !s.IsGranted) &&
                    !database.LabReportDocuments.Any(d => d.LabReportId == l.Id && d.Status != "clean"))))),
            await Group(Shared("nutrition_plans").Where(c => !database.NutritionPlans.Any(p => p.ClientId == c.Id && p.Status == NutritionPlanStatus.Active))));
        await transaction.CommitAsync(token);
        return Ok(response);
    }
}
