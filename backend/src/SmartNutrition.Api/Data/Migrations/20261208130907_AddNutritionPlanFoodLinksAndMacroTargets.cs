using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartNutrition.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddNutritionPlanFoodLinksAndMacroTargets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "carbs_target_percent",
                table: "nutrition_plans",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "fat_target_percent",
                table: "nutrition_plans",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "protein_target_percent",
                table: "nutrition_plans",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_nutrition_plans_macro_targets",
                table: "nutrition_plans",
                sql: "(carbs_target_percent IS NULL AND protein_target_percent IS NULL AND fat_target_percent IS NULL) OR (carbs_target_percent BETWEEN 0 AND 100 AND protein_target_percent BETWEEN 0 AND 100 AND fat_target_percent BETWEEN 0 AND 100 AND carbs_target_percent + protein_target_percent + fat_target_percent = 100)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_nutrition_plans_macro_targets",
                table: "nutrition_plans");

            migrationBuilder.DropColumn(
                name: "carbs_target_percent",
                table: "nutrition_plans");

            migrationBuilder.DropColumn(
                name: "fat_target_percent",
                table: "nutrition_plans");

            migrationBuilder.DropColumn(
                name: "protein_target_percent",
                table: "nutrition_plans");
        }
    }
}
