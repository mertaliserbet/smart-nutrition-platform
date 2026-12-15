using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartNutrition.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReplaceUsdaCatalogWithProjectFoods : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_food_items_preparation",
                table: "food_items");

            migrationBuilder.DropCheckConstraint(
                name: "ck_food_items_source",
                table: "food_items");

            migrationBuilder.AddColumn<string>(
                name: "category",
                table: "food_items",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            // Every existing row comes from the retired USDA catalogue: it becomes inactive, is left out of
            // search and photo matching, and stays readable for meals and plans that already reference it.
            migrationBuilder.AddColumn<bool>(
                name: "is_active",
                table: "food_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);
            // The default only retires the existing rows; new rows always state is_active explicitly.
            migrationBuilder.Sql("ALTER TABLE food_items ALTER COLUMN is_active DROP DEFAULT;");

            migrationBuilder.CreateIndex(
                name: "ux_food_items_active_record",
                table: "food_items",
                columns: new[] { "data_source", "source_food_id" },
                unique: true,
                filter: "is_active");

            migrationBuilder.AddCheckConstraint(
                name: "ck_food_items_preparation",
                table: "food_items",
                sql: "preparation IN ('raw','cooked','ready','unknown')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_food_items_source",
                table: "food_items",
                sql: "length(btrim(source_food_id)) > 0 AND length(btrim(source_version)) > 0 AND ((data_source = 'usda' AND source_data_type IN ('Foundation','SR Legacy') AND NOT is_active AND category IS NULL) OR (data_source = 'project' AND source_data_type IN ('ingredient','dish') AND preparation IN ('raw','cooked','ready') AND category IS NOT NULL AND category ~ '^[a-z]+(-[a-z]+)*$'))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE food_items IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM food_items WHERE data_source <> 'usda') THEN
                        RAISE EXCEPTION 'Cannot restore the USDA-only catalogue while project food records exist.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropIndex(
                name: "ux_food_items_active_record",
                table: "food_items");

            migrationBuilder.DropCheckConstraint(
                name: "ck_food_items_preparation",
                table: "food_items");

            migrationBuilder.DropCheckConstraint(
                name: "ck_food_items_source",
                table: "food_items");

            migrationBuilder.DropColumn(
                name: "category",
                table: "food_items");

            migrationBuilder.DropColumn(
                name: "is_active",
                table: "food_items");

            migrationBuilder.AddCheckConstraint(
                name: "ck_food_items_preparation",
                table: "food_items",
                sql: "preparation IN ('raw','cooked','unknown')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_food_items_source",
                table: "food_items",
                sql: "data_source = 'usda' AND source_data_type IN ('Foundation','SR Legacy') AND length(btrim(source_food_id)) > 0 AND length(btrim(source_version)) > 0");
        }
    }
}
