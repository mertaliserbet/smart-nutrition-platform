using System.Text.Json.Serialization;
using SmartNutrition.Api.Features.MealLogs;
using SmartNutrition.Api.Features.NutritionPlans;

namespace SmartNutrition.Api.Features.FoodAnalyses;

public sealed class FoodAnalysisMealPreviewRequest
{
    [JsonRequired] public IReadOnlyList<MealLogItemRequest>? Items { get; init; }
}
public sealed record FoodAnalysisMealItemPreviewResponse(int? SuggestionIndex, Guid? FoodItemId, string DisplayName,
    string Preparation, decimal? QuantityGrams, string? SourcePortionId, decimal? PortionAmount,
    decimal? CaloriesKcal, decimal? ProteinGrams, decimal? CarbsGrams, decimal? FatGrams, bool IsEstimated);
public sealed record FoodAnalysisMealPreviewResponse(Guid FoodAnalysisId, IReadOnlyList<FoodAnalysisMealItemPreviewResponse> Items,
    MealLogNutritionSummary Nutrition, bool IsPartial, bool RequiresUserConfirmation);

internal static class FoodAnalysisMealErrors
{
    internal static readonly IReadOnlyDictionary<string, string> Messages = new Dictionary<string, string>
    {
        ["food_analysis_not_ready"] = "A completed usable food analysis is required.",
        ["food_analysis_already_confirmed"] = "This analysis has already been used to create a meal.",
        ["food_components_overlap"] = "A dish and its included components cannot both be counted.",
        ["catalog_nutrients_server_calculated"] = "Nutrition values are calculated by the server.",
        ["invalid_food_reference"] = "The selected catalogue food or portion is unavailable."
    };
}
