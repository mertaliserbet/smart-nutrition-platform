using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Features.Relationships;
using SmartNutrition.Api.Infrastructure;

namespace SmartNutrition.Api.Features.NutritionPlans;

// A dietitian's reusable program content: no client, no dates, no versions.
public sealed class NutritionPlanTemplate
{
    private NutritionPlanTemplate() { }
    internal NutritionPlanTemplate(Guid id, Guid dietitianId, NutritionPlanSnapshot content, DateTimeOffset now)
    { Id = id; DietitianId = dietitianId; CreatedAt = RecordTime.Normalize(now); Revise(content, now); }
    public Guid Id { get; private set; }
    public Guid DietitianId { get; private set; }
    public string Title { get; private set; } = null!;
    public decimal? DailyCaloriesTargetKcal { get; private set; }
    public decimal? DailyWaterTargetMl { get; private set; }
    public int? CarbsTargetPercent { get; private set; }
    public int? ProteinTargetPercent { get; private set; }
    public int? FatTargetPercent { get; private set; }
    [JsonIgnore] public string ItemsJson { get; private set; } = "[]";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    internal void Revise(NutritionPlanSnapshot content, DateTimeOffset now)
    {
        Title = content.Title; DailyCaloriesTargetKcal = content.DailyCaloriesTargetKcal; DailyWaterTargetMl = content.DailyWaterTargetMl;
        CarbsTargetPercent = content.CarbsTargetPercent; ProteinTargetPercent = content.ProteinTargetPercent; FatTargetPercent = content.FatTargetPercent;
        ItemsJson = JsonSerializer.Serialize(content.Items, NutritionPlan.Json); UpdatedAt = RecordTime.Normalize(now);
    }
    internal static void Configure(ModelBuilder builder)
    {
        var rows = builder.Entity<NutritionPlanTemplate>();
        rows.ToTable("nutrition_plan_templates", table =>
        {
            table.HasCheckConstraint("ck_nutrition_plan_templates_title", "char_length(btrim(title)) BETWEEN 1 AND 120");
            table.HasCheckConstraint("ck_nutrition_plan_templates_targets", "(daily_calories_target_kcal IS NULL OR (daily_calories_target_kcal > 0 AND daily_calories_target_kcal < 'Infinity'::numeric)) AND (daily_water_target_ml IS NULL OR (daily_water_target_ml > 0 AND daily_water_target_ml < 'Infinity'::numeric))");
            table.HasCheckConstraint("ck_nutrition_plan_templates_macro_targets", "(carbs_target_percent IS NULL AND protein_target_percent IS NULL AND fat_target_percent IS NULL) OR (carbs_target_percent BETWEEN 0 AND 100 AND protein_target_percent BETWEEN 0 AND 100 AND fat_target_percent BETWEEN 0 AND 100 AND carbs_target_percent + protein_target_percent + fat_target_percent = 100)");
            table.HasCheckConstraint("ck_nutrition_plan_templates_items", "jsonb_typeof(items) = 'array' AND jsonb_array_length(items) BETWEEN 1 AND 100");
            table.HasCheckConstraint("ck_nutrition_plan_templates_times", "updated_at >= created_at");
        });
        rows.HasKey(x => x.Id).HasName("pk_nutrition_plan_templates"); rows.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        rows.Property(x => x.DietitianId).HasColumnName("dietitian_id"); rows.Property(x => x.Title).HasColumnName("title").IsRequired();
        rows.Property(x => x.DailyCaloriesTargetKcal).HasColumnName("daily_calories_target_kcal").HasColumnType("numeric");
        rows.Property(x => x.DailyWaterTargetMl).HasColumnName("daily_water_target_ml").HasColumnType("numeric");
        rows.Property(x => x.CarbsTargetPercent).HasColumnName("carbs_target_percent"); rows.Property(x => x.ProteinTargetPercent).HasColumnName("protein_target_percent");
        rows.Property(x => x.FatTargetPercent).HasColumnName("fat_target_percent");
        rows.Property(x => x.ItemsJson).HasColumnName("items").HasColumnType("jsonb").IsRequired();
        rows.Property(x => x.CreatedAt).HasColumnName("created_at"); rows.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        rows.HasOne<DietitianProfile>().WithMany().HasForeignKey(x => x.DietitianId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_nutrition_plan_templates_dietitian_id");
        rows.HasIndex(x => new { x.DietitianId, x.UpdatedAt, x.Id }).HasDatabaseName("ix_nutrition_plan_templates_dietitian_updated");
    }
}

public sealed class NutritionPlanTemplateRequest
{
    [JsonRequired] public string? Title { get; init; }
    public decimal? DailyCaloriesTargetKcal { get; init; }
    public decimal? DailyWaterTargetMl { get; init; }
    public int? CarbsTargetPercent { get; init; }
    public int? ProteinTargetPercent { get; init; }
    public int? FatTargetPercent { get; init; }
    [JsonRequired] public IReadOnlyList<NutritionPlanItemRequest>? Items { get; init; }
}
public sealed record NutritionPlanTemplateResponse(Guid Id, string Title, decimal? DailyCaloriesTargetKcal, decimal? DailyWaterTargetMl,
    int? CarbsTargetPercent, int? ProteinTargetPercent, int? FatTargetPercent, IReadOnlyList<NutritionPlanItem> Items, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    internal static NutritionPlanTemplateResponse From(NutritionPlanTemplate row) => new(row.Id, row.Title, row.DailyCaloriesTargetKcal, row.DailyWaterTargetMl,
        row.CarbsTargetPercent, row.ProteinTargetPercent, row.FatTargetPercent,
        JsonSerializer.Deserialize<List<NutritionPlanItem>>(row.ItemsJson, NutritionPlan.Json) ?? throw new InvalidOperationException("Template content is unavailable."),
        row.CreatedAt, row.UpdatedAt);
}

[ApiController, Route("api/v1/nutrition-plan-templates")]
[Authorize(AuthenticationSchemes = WebSessionAuthentication.AccountScheme, Roles = "client,dietitian")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class NutritionPlanTemplatesController(AppDbContext database, RelationshipAccessService access, NutritionPlanService plans, TimeProvider clock) : ControllerBase
{
    internal const int MaximumPerDietitian = 200;
    private bool HasBody => HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true;
    private async Task<Guid> Dietitian(CancellationToken token)
    {
        var actor = await access.RequireAsync(User, token, Request, asDietitian: true);
        if (actor.DietitianId is null || !actor.IsDietitianVerified) throw new ResourceOperationException(403);
        return actor.DietitianId.Value;
    }
    // Same item rules as a program; the dates are not part of a template.
    private async Task<NutritionPlanSnapshot> Content(Guid id, NutritionPlanTemplateRequest request, CancellationToken token)
    {
        var content = NutritionPlanValidation.Create(id, new CreateNutritionPlanRequest { Title = request.Title, StartDate = DateOnly.MinValue,
            DailyCaloriesTargetKcal = request.DailyCaloriesTargetKcal, DailyWaterTargetMl = request.DailyWaterTargetMl, CarbsTargetPercent = request.CarbsTargetPercent,
            ProteinTargetPercent = request.ProteinTargetPercent, FatTargetPercent = request.FatTargetPercent, Items = request.Items });
        await plans.RequireFoodsAsync(content, token); return content;
    }
    private async Task<NutritionPlanTemplate> Own(Guid id, Guid dietitianId, CancellationToken token) =>
        await database.Set<NutritionPlanTemplate>().SingleOrDefaultAsync(x => x.Id == id && x.DietitianId == dietitianId, token) ?? throw new ResourceOperationException(404);

    [HttpGet, ProducesResponseType<PagedResponse<NutritionPlanTemplateResponse>>(200)]
    public async Task<IActionResult> List([FromQuery, BindRequired] int page, [FromQuery, BindRequired] int pageSize, CancellationToken token)
    {
        if (HasBody || !DietitiansController.ValidPage(page, pageSize) || pageSize > 100 || Request.Query.Keys.Any(x => x is not ("page" or "pageSize")))
            return BadRequest(ApiErrors.Create(HttpContext, 400));
        var dietitianId = await Dietitian(token);
        var query = database.Set<NutritionPlanTemplate>().AsNoTracking().Where(x => x.DietitianId == dietitianId);
        var rows = await query.OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(token);
        return Ok(new PagedResponse<NutritionPlanTemplateResponse>(rows.Select(NutritionPlanTemplateResponse.From).ToList(), await query.CountAsync(token)));
    }
    [HttpPost, Consumes("application/json"), RequestSizeLimit(131072), ProducesResponseType<NutritionPlanTemplateResponse>(201)]
    public async Task<IActionResult> Create(NutritionPlanTemplateRequest request, CancellationToken token)
    {
        if (Request.Query.Count != 0 || !await WebSessionAuthentication.ValidMutationAsync(HttpContext)) return BadRequest(ApiErrors.Create(HttpContext, 400));
        var dietitianId = await Dietitian(token); var id = Guid.NewGuid(); var content = await Content(id, request, token);
        if (await database.Set<NutritionPlanTemplate>().CountAsync(x => x.DietitianId == dietitianId, token) >= MaximumPerDietitian) throw new ResourceOperationException(409);
        var row = new NutritionPlanTemplate(id, dietitianId, content, clock.GetUtcNow());
        database.Add(row); await database.SaveChangesAsync(token);
        return Created($"/api/v1/nutrition-plan-templates/{id}", NutritionPlanTemplateResponse.From(row));
    }
    // Replaces the whole template; there is no partial update.
    [HttpPatch("{templateId:guid}"), Consumes("application/json"), RequestSizeLimit(131072), ProducesResponseType<NutritionPlanTemplateResponse>(200)]
    public async Task<IActionResult> Replace(Guid templateId, NutritionPlanTemplateRequest request, CancellationToken token)
    {
        if (Request.Query.Count != 0 || !await WebSessionAuthentication.ValidMutationAsync(HttpContext)) return BadRequest(ApiErrors.Create(HttpContext, 400));
        var row = await Own(templateId, await Dietitian(token), token);
        row.Revise(await Content(templateId, request, token), clock.GetUtcNow()); await database.SaveChangesAsync(token);
        return Ok(NutritionPlanTemplateResponse.From(row));
    }
    [HttpDelete("{templateId:guid}"), ProducesResponseType(204)]
    public async Task<IActionResult> Delete(Guid templateId, CancellationToken token)
    {
        if (HasBody || Request.Query.Count != 0 || !await WebSessionAuthentication.ValidMutationAsync(HttpContext)) return BadRequest(ApiErrors.Create(HttpContext, 400));
        database.Remove(await Own(templateId, await Dietitian(token), token)); await database.SaveChangesAsync(token);
        return NoContent();
    }
}
