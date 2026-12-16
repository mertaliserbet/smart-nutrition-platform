namespace SmartNutrition.Api.Tests;

internal static class MealLogMigrationSnapshot
{
    // Historical migrations predate later additive nullable columns. Ignore ONLY those
    // columns' null defaults; a non-null value remains in the fingerprint and therefore
    // cannot be silently lost or manufactured.
    private static readonly Dictionary<string, string[]> AddedNullable = new()
    {
        ["meal_logs"] = ["food_analysis_confirmed_at"],
        ["nutrition_plans"] = ["carbs_target_percent", "fat_target_percent", "protein_target_percent"],
    };

    internal static string RowJson(string table) => AddedNullable.TryGetValue(table, out var columns)
        ? columns.Aggregate("to_jsonb(t)", (json, c) => $"(CASE WHEN {json}->'{c}' = 'null'::jsonb THEN {json}-'{c}' ELSE {json} END)")
        : "to_jsonb(t)";
}
