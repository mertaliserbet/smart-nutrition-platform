using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartNutrition.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddNutritionPlanTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "nutrition_plan_templates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    dietitian_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    daily_calories_target_kcal = table.Column<decimal>(type: "numeric", nullable: true),
                    daily_water_target_ml = table.Column<decimal>(type: "numeric", nullable: true),
                    carbs_target_percent = table.Column<int>(type: "integer", nullable: true),
                    protein_target_percent = table.Column<int>(type: "integer", nullable: true),
                    fat_target_percent = table.Column<int>(type: "integer", nullable: true),
                    items = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_nutrition_plan_templates", x => x.id);
                    table.CheckConstraint("ck_nutrition_plan_templates_items", "jsonb_typeof(items) = 'array' AND jsonb_array_length(items) BETWEEN 1 AND 100");
                    table.CheckConstraint("ck_nutrition_plan_templates_macro_targets", "(carbs_target_percent IS NULL AND protein_target_percent IS NULL AND fat_target_percent IS NULL) OR (carbs_target_percent BETWEEN 0 AND 100 AND protein_target_percent BETWEEN 0 AND 100 AND fat_target_percent BETWEEN 0 AND 100 AND carbs_target_percent + protein_target_percent + fat_target_percent = 100)");
                    table.CheckConstraint("ck_nutrition_plan_templates_targets", "(daily_calories_target_kcal IS NULL OR (daily_calories_target_kcal > 0 AND daily_calories_target_kcal < 'Infinity'::numeric)) AND (daily_water_target_ml IS NULL OR (daily_water_target_ml > 0 AND daily_water_target_ml < 'Infinity'::numeric))");
                    table.CheckConstraint("ck_nutrition_plan_templates_times", "updated_at >= created_at");
                    table.CheckConstraint("ck_nutrition_plan_templates_title", "char_length(btrim(title)) BETWEEN 1 AND 120");
                    table.ForeignKey(
                        name: "fk_nutrition_plan_templates_dietitian_id",
                        column: x => x.dietitian_id,
                        principalTable: "dietitian_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_nutrition_plan_templates_dietitian_updated",
                table: "nutrition_plan_templates",
                columns: new[] { "dietitian_id", "updated_at", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "nutrition_plan_templates");
        }
    }
}
