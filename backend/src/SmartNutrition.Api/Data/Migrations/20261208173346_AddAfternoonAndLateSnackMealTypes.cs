using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartNutrition.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAfternoonAndLateSnackMealTypes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_meal_logs_type",
                table: "meal_logs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_meal_logs_type",
                table: "meal_logs",
                sql: "meal_type IN ('breakfast','lunch','snack','afternoon_snack','dinner','late_snack','other')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_meal_logs_type",
                table: "meal_logs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_meal_logs_type",
                table: "meal_logs",
                sql: "meal_type IN ('breakfast','lunch','dinner','snack','other')");
        }
    }
}
