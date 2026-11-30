using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.FoodItems;
using SmartNutrition.Api.Features.MealLogs;
using SmartNutrition.Api.Features.NutritionPlans;
using SmartNutrition.Api.Features.Relationships;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Features.FoodAnalyses;

public sealed class FoodAnalysisMealService(AppDbContext database, TimeProvider clock)
{
    internal async Task<FoodAnalysisMealPreviewResponse> PreviewAsync(Guid clientId, Guid analysisId,
        FoodAnalysisMealPreviewRequest request, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var analysis = await ReadAnalysisAsync(database, clientId, analysisId, token);
        var items = await ResolveAsync(analysis, request.Items, token);
        var summary = Summary(items);
        await transaction.CommitAsync(token);
        return new(analysisId, items, summary, IsPartial(summary), true);
    }

    internal async Task<MealLogResponse> CreateAsync(Guid clientId, CreateMealLogRequest request, CancellationToken token)
    {
        // Preserve manual POST's semantics; only this branch enables analysis references.
        if (request.Source != RecordSource.AiAssisted || request.IsConfirmed != true || request.FoodAnalysisId is null || request.FoodAnalysisId == Guid.Empty)
            throw new ResourceOperationException(422);
        MealLogValidation.ValidateMetadata(request.MealType, request.ConsumedAt, request.Note);
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await LockOwnerAsync(clientId, token);
        var analysis = await LockAnalysisAsync(clientId, request.FoodAnalysisId.Value, token);
        if (await database.MealLogs.IgnoreQueryFilters().AnyAsync(x => x.FoodAnalysisId == request.FoodAnalysisId, token))
            throw new ResourceOperationException(409, "food_analysis_already_confirmed");
        var items = await ResolveAsync(analysis, request.Items, token);
        _ = Summary(items); // Overflow must fail before any meal is inserted.
        var id = Guid.NewGuid(); var now = RecordTime.Normalize(clock.GetUtcNow());
        var log = new MealLog(id, clientId, request.MealType, RecordTime.Normalize(request.ConsumedAt), RecordSource.AiAssisted,
            now, ToEntities(id, items), request.Note, request.FoodAnalysisId);
        log.ConfirmFoodAnalysis(now);
        database.MealLogs.Add(log); MealLogService.SetPositions(database, log);
        await database.SaveChangesAsync(token); await transaction.CommitAsync(token);
        return MealLogResponse.From(log);
    }

    internal async Task<MealLogResponse> PatchAsync(Guid clientId, Guid id, Guid analysisId, PatchMealLogRequest request, CancellationToken token)
    {
        var fields = new[] { request.MealType, request.ConsumedAt, request.Items, request.Note, request.FoodAnalysisId, request.IsConfirmed };
        if (fields.All(x => x.ValueKind == JsonValueKind.Undefined)) throw new ResourceOperationException(400);
        if (request.MealType.ValueKind == JsonValueKind.Null || request.ConsumedAt.ValueKind == JsonValueKind.Null || request.Items.ValueKind == JsonValueKind.Null)
            throw new ResourceOperationException(422);
        if (request.FoodAnalysisId.ValueKind != JsonValueKind.Undefined && MealLogValidation.ReadPatch<Guid?>(request.FoodAnalysisId, null) != analysisId)
            throw new ResourceOperationException(422);
        var replaceItems = request.Items.ValueKind != JsonValueKind.Undefined;
        if (replaceItems && MealLogValidation.ReadPatch<bool?>(request.IsConfirmed, null) != true ||
            !replaceItems && request.IsConfirmed.ValueKind != JsonValueKind.Undefined)
            throw new ResourceOperationException(422);
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await LockOwnerAsync(clientId, token);
        // Lock analysis before meal, matching confirmation and migration rollback order.
        var analysis = await LockAnalysisAsync(clientId, analysisId, token);
        var log = await database.MealLogs.FromSqlInterpolated($"SELECT * FROM meal_logs WHERE id={id} AND client_id={clientId} AND deleted_at IS NULL FOR UPDATE")
            .Include(x => x.Items.OrderBy(item => EF.Property<int>(item, "Position"))).SingleOrDefaultAsync(token) ?? throw new ResourceOperationException(404);
        if (log.FoodAnalysisId != analysisId || log.Source != RecordSource.AiAssisted) throw new ResourceOperationException(409);
        var mealType = MealLogValidation.ReadPatch(request.MealType, log.MealType);
        var consumedAt = MealLogValidation.ReadPatch(request.ConsumedAt, log.ConsumedAt);
        var note = MealLogValidation.ReadPatch(request.Note, log.Note);
        MealLogValidation.ValidateMetadata(mealType, consumedAt, note);
        IReadOnlyList<MealLogItem> items = log.Items;
        if (replaceItems)
        {
            var input = MealLogValidation.ReadPatch<IReadOnlyList<MealLogItemRequest>?>(request.Items, null);
            var resolved = await ResolveAsync(analysis, input, token); _ = Summary(resolved);
            items = ToEntities(log.Id, resolved);
            database.MealLogItems.RemoveRange(log.Items);
        }
        // Metadata-only patches keep the stored nutrition snapshot, even if a catalogue
        // row was changed later. Replacing items is an explicit recalculation/confirmation.
        var validated = new MealLog(log.Id, clientId, mealType, RecordTime.Normalize(consumedAt), log.Source, log.CreatedAt, items, note, analysisId);
        log.Revise(validated, replaceItems);
        if (replaceItems) MealLogService.SetPositions(database, log);
        await database.SaveChangesAsync(token); await transaction.CommitAsync(token);
        return MealLogResponse.From(log);
    }

    private async Task LockOwnerAsync(Guid clientId, CancellationToken token)
    {
        var userId = await database.ClientProfiles.Where(x => x.Id == clientId).Select(x => x.UserId).SingleAsync(token);
        var user = await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE id={userId} FOR UPDATE").AsNoTracking().SingleAsync(token);
        if (!user.IsEmailVerified || user.Role == UserRole.Admin) throw new ResourceOperationException(401);
        await database.ClientProfiles.FromSqlInterpolated($"SELECT * FROM client_profiles WHERE id={clientId} FOR UPDATE").AsNoTracking().SingleAsync(token);
    }

    private async Task<FoodAnalysisResult> LockAnalysisAsync(Guid clientId, Guid id, CancellationToken token)
    {
        var row = await database.FoodAnalyses.FromSqlInterpolated($"SELECT * FROM food_analyses WHERE id={id} AND client_id={clientId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(token) ?? throw new ResourceOperationException(404);
        return UsableResult(row);
    }
    internal static async Task<FoodAnalysisResult> ReadAnalysisAsync(AppDbContext database, Guid clientId, Guid id, CancellationToken token)
    {
        var row = await database.FoodAnalyses.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ClientId == clientId, token)
            ?? throw new ResourceOperationException(404);
        return UsableResult(row);
    }
    private static FoodAnalysisResult UsableResult(FoodAnalysis row)
    {
        if (row.Status != "completed" || row.ResultJson is null) throw new ResourceOperationException(409, "food_analysis_not_ready");
        var output = JsonSerializer.Deserialize<ValidatedFoodAnalysis>(row.ResultJson, FoodAnalysisOutput.Json)
            ?? throw new InvalidOperationException("Analysis result is unavailable.");
        if (output.Result.ImageAssessment != "food" || output.Result.ImageQuality != "usable" || output.Result.Suggestions.Length == 0)
            throw new ResourceOperationException(409, "food_analysis_not_ready");
        return output.Result;
    }

    private async Task<FoodAnalysisMealItemPreviewResponse[]> ResolveAsync(FoodAnalysisResult analysis, IReadOnlyList<MealLogItemRequest>? input, CancellationToken token)
    {
        if (input is null || input.Count is < 1 or > 100 || input.Any(x => x is null)) throw new ResourceOperationException(422);
        var ids = input.Where(x => x.FoodItemId is not null).Select(x => x.FoodItemId!.Value).Distinct().ToArray();
        var foods = await database.FoodItems.AsNoTracking().Where(x => ids.Contains(x.Id)).Include(x => x.Portions).ToDictionaryAsync(x => x.Id, token);
        return Resolve(analysis, input, foods);
    }

    internal static FoodAnalysisMealItemPreviewResponse[] Resolve(FoodAnalysisResult analysis, IReadOnlyList<MealLogItemRequest> input,
        IReadOnlyDictionary<Guid, FoodItem> foods)
    {
        if (input.Count is < 1 or > 100 || input.Any(x => x is null)) throw new ResourceOperationException(422);
        try
        {
            var foodIds = new HashSet<Guid>(); var names = new HashSet<string>(StringComparer.Ordinal);
            var result = input.Select(item =>
            {
                if (!MealLogValidation.ValidText(item.DisplayName) || item.RecipeId is not null || item.QuantityGrams is <= 0 ||
                    item.SuggestionIndex is { } index && (index < 0 || index >= analysis.Suggestions.Length)) throw new ResourceOperationException(422);
                if (item.CaloriesKcal is not null || item.ProteinGrams is not null || item.CarbsGrams is not null || item.FatGrams is not null)
                    throw new ResourceOperationException(422, "catalog_nutrients_server_calculated");
                if (item.FoodItemId is { } foodId && !foodIds.Add(foodId) || !names.Add(FoodItemText.Normalize(item.DisplayName!)))
                    throw new ResourceOperationException(422, "food_components_overlap");
                FoodItem? food = null;
                if (item.FoodItemId is { } selected && (!foods.TryGetValue(selected, out food) || selected == Guid.Empty))
                    throw new ResourceOperationException(422, "invalid_food_reference");
                decimal? grams = item.QuantityGrams;
                if (item.SourcePortionId is not null)
                {
                    if (item.QuantityGrams is not null || item.PortionAmount is not > 0 || food is null ||
                        item.SourcePortionId.Length > 100 || string.IsNullOrWhiteSpace(item.SourcePortionId)) throw new ResourceOperationException(422);
                    var portion = food.Portions.SingleOrDefault(x => x.SourcePortionId == item.SourcePortionId)
                        ?? throw new ResourceOperationException(422, "invalid_food_reference");
                    grams = checked(portion.GramWeight * item.PortionAmount.Value / portion.SourceAmount);
                    if (grams <= 0) throw new ResourceOperationException(422);
                }
                else if (item.PortionAmount is not null) throw new ResourceOperationException(422);
                return new FoodAnalysisMealItemPreviewResponse(item.SuggestionIndex, item.FoodItemId, item.DisplayName!.Trim(), food?.Preparation ?? "unknown", grams,
                    item.SourcePortionId, item.PortionAmount, Nutrient(food?.CaloriesKcal, grams), Nutrient(food?.ProteinGrams, grams),
                    Nutrient(food?.CarbsGrams, grams), Nutrient(food?.FatGrams, grams), true);
            }).ToArray();
            CheckComponents(analysis, result, foods);
            return result;
        }
        catch (OverflowException) { throw new ResourceOperationException(422); }
    }

    private static decimal? Nutrient(decimal? per100, decimal? grams) => per100 is { } value && grams is { } quantity ? checked(value * quantity / 100m) : null;

    private static void CheckComponents(FoodAnalysisResult analysis, FoodAnalysisMealItemPreviewResponse[] selected, IReadOnlyDictionary<Guid, FoodItem> foods)
    {
        HashSet<string> Labels(FoodAnalysisMealItemPreviewResponse item)
        {
            var labels = new HashSet<string>(StringComparer.Ordinal) { FoodItemText.Normalize(item.DisplayName) };
            if (item.FoodItemId is { } id)
            {
                labels.Add(FoodItemText.Normalize(foods[id].Name));
                foreach (var alias in foods[id].Aliases) labels.Add(FoodItemText.Normalize(alias));
            }
            return labels;
        }
        var labels = selected.Select(Labels).ToArray();
        for (var index = 0; index < analysis.Suggestions.Length; index++)
        {
            var suggestion = analysis.Suggestions[index];
            var wholeNames = suggestion.Alternatives.Select(x => FoodItemText.Normalize(x.DisplayName))
                .Append(FoodItemText.Normalize(suggestion.DisplayName)).ToHashSet(StringComparer.Ordinal);
            var components = suggestion.VisibleComponents.Select(FoodItemText.Normalize).ToHashSet(StringComparer.Ordinal);
            for (var whole = 0; whole < selected.Length; whole++)
            {
                // Provenance may be shared when a user replaces one mixed dish with
                // separately measured ingredients. Only a retained whole-dish label
                // establishes a whole dish; suggestionIndex alone cannot do that.
                if (!labels[whole].Overlaps(wholeNames)) continue;
                for (var other = 0; other < selected.Length; other++)
                    if (other != whole && labels[other].Overlaps(components)) throw new ResourceOperationException(422, "food_components_overlap");
            }
        }
    }

    internal static MealLogNutritionSummary Summary(IReadOnlyList<FoodAnalysisMealItemPreviewResponse> items)
    {
        try
        {
            NutritionValueSummary Value(Func<FoodAnalysisMealItemPreviewResponse, decimal?> select) =>
                new(items.Where(x => select(x) is not null).Aggregate(0m, (sum, x) => checked(sum + select(x)!.Value)), items.Count(x => select(x) is null));
            return new(0, items.Count, items.Count, Value(x => x.CaloriesKcal), Value(x => x.ProteinGrams), Value(x => x.CarbsGrams), Value(x => x.FatGrams));
        }
        catch (OverflowException) { throw new ResourceOperationException(422); }
    }
    private static bool IsPartial(MealLogNutritionSummary summary) => new[] { summary.CaloriesKcal, summary.ProteinGrams, summary.CarbsGrams, summary.FatGrams }.Any(x => x.MissingItemCount > 0);
    private static MealLogItem[] ToEntities(Guid id, IEnumerable<FoodAnalysisMealItemPreviewResponse> items) => items.Select(x =>
        new MealLogItem(Guid.NewGuid(), id, x.DisplayName, true, x.QuantityGrams, x.CaloriesKcal, x.ProteinGrams, x.CarbsGrams, x.FatGrams, x.FoodItemId)).ToArray();
}
