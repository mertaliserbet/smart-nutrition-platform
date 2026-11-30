using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartNutrition.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFoodAnalysisMealConfirmation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("LOCK TABLE food_analyses, meal_logs, meal_log_items IN ACCESS EXCLUSIVE MODE;");
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "food_analysis_confirmed_at",
                table: "meal_logs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "ak_food_analyses_id_client_id",
                table: "food_analyses",
                columns: new[] { "id", "client_id" });

            migrationBuilder.CreateIndex(
                name: "ix_meal_logs_food_analysis_client_id",
                table: "meal_logs",
                columns: new[] { "food_analysis_id", "client_id" });

            migrationBuilder.CreateIndex(
                name: "ux_meal_logs_food_analysis_id",
                table: "meal_logs",
                column: "food_analysis_id",
                unique: true,
                filter: "food_analysis_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_meal_logs_analysis_confirmation",
                table: "meal_logs",
                sql: "(source = 'ai_assisted' AND food_analysis_id IS NOT NULL AND food_analysis_confirmed_at IS NOT NULL AND food_analysis_confirmed_at >= created_at) OR (source <> 'ai_assisted' AND food_analysis_id IS NULL AND food_analysis_confirmed_at IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_meal_log_items_food_item_id",
                table: "meal_log_items",
                column: "food_item_id");

            migrationBuilder.AddForeignKey(
                name: "fk_meal_log_items_food_item_id",
                table: "meal_log_items",
                column: "food_item_id",
                principalTable: "food_items",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_meal_logs_owned_food_analysis",
                table: "meal_logs",
                columns: new[] { "food_analysis_id", "client_id" },
                principalTable: "food_analyses",
                principalColumns: new[] { "id", "client_id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                -- Match confirmation/AI correction order; lock before checking evidence.
                LOCK TABLE food_analyses, meal_logs, meal_log_items IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM meal_logs WHERE food_analysis_id IS NOT NULL OR food_analysis_confirmed_at IS NOT NULL)
                       OR EXISTS (SELECT 1 FROM meal_log_items WHERE food_item_id IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot remove catalogue meal confirmation while records exist.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropForeignKey(
                name: "fk_meal_log_items_food_item_id",
                table: "meal_log_items");

            migrationBuilder.DropForeignKey(
                name: "fk_meal_logs_owned_food_analysis",
                table: "meal_logs");

            migrationBuilder.DropIndex(
                name: "ix_meal_logs_food_analysis_client_id",
                table: "meal_logs");

            migrationBuilder.DropIndex(
                name: "ux_meal_logs_food_analysis_id",
                table: "meal_logs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_meal_logs_analysis_confirmation",
                table: "meal_logs");

            migrationBuilder.DropIndex(
                name: "ix_meal_log_items_food_item_id",
                table: "meal_log_items");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_food_analyses_id_client_id",
                table: "food_analyses");

            migrationBuilder.DropColumn(
                name: "food_analysis_confirmed_at",
                table: "meal_logs");
        }
    }
}
