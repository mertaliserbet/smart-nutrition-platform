namespace SmartNutrition.Api.Tests;

internal static class MealLogMigrationSnapshot
{
    // Historical migrations predate M10's additive nullable confirmation column.
    // Ignore ONLY that column's null default; a non-null confirmation remains in
    // the fingerprint and therefore cannot be silently lost or manufactured.
    internal static string RowJson(string table) => table == "meal_logs"
        ? "(CASE WHEN to_jsonb(t)->'food_analysis_confirmed_at' = 'null'::jsonb THEN to_jsonb(t)-'food_analysis_confirmed_at' ELSE to_jsonb(t) END)"
        : "to_jsonb(t)";
}
