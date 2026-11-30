using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartNutrition.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFoodCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "food_items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    original_name = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    aliases = table.Column<string[]>(type: "text[]", nullable: false),
                    preparation = table.Column<string>(type: "text", nullable: false),
                    preparation_description = table.Column<string>(type: "text", nullable: false),
                    serving_basis_grams = table.Column<decimal>(type: "numeric", nullable: false),
                    calories_kcal = table.Column<decimal>(type: "numeric", nullable: true),
                    protein_grams = table.Column<decimal>(type: "numeric", nullable: true),
                    carbs_grams = table.Column<decimal>(type: "numeric", nullable: true),
                    fat_grams = table.Column<decimal>(type: "numeric", nullable: true),
                    data_source = table.Column<string>(type: "text", nullable: false),
                    source_food_id = table.Column<string>(type: "text", nullable: false),
                    source_data_type = table.Column<string>(type: "text", nullable: false),
                    source_version = table.Column<string>(type: "text", nullable: false),
                    source_url = table.Column<string>(type: "text", nullable: false),
                    source_archive_sha256 = table.Column<string>(type: "text", nullable: false),
                    license = table.Column<string>(type: "text", nullable: false),
                    license_url = table.Column<string>(type: "text", nullable: false),
                    nutrient_mapping = table.Column<string>(type: "jsonb", nullable: false),
                    source_record = table.Column<string>(type: "jsonb", nullable: false),
                    source_record_sha256 = table.Column<string>(type: "text", nullable: false),
                    normalized_name = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    search_text = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_food_items", x => x.id);
                    table.CheckConstraint("ck_food_items_aliases", "cardinality(aliases) <= 100 AND array_position(aliases, NULL) IS NULL");
                    table.CheckConstraint("ck_food_items_basis", "serving_basis_grams = 100");
                    table.CheckConstraint("ck_food_items_calories_kcal", "calories_kcal IS NULL OR (calories_kcal >= 0 AND calories_kcal < 'Infinity'::numeric)");
                    table.CheckConstraint("ck_food_items_carbs_grams", "carbs_grams IS NULL OR (carbs_grams >= 0 AND carbs_grams < 'Infinity'::numeric)");
                    table.CheckConstraint("ck_food_items_fat_grams", "fat_grams IS NULL OR (fat_grams >= 0 AND fat_grams < 'Infinity'::numeric)");
                    table.CheckConstraint("ck_food_items_hashes", "source_record_sha256 ~ '^[0-9a-f]{64}$' AND source_archive_sha256 ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_food_items_names", "length(btrim(name)) > 0 AND length(btrim(original_name)) > 0 AND length(btrim(normalized_name)) > 0 AND length(btrim(search_text)) > 0");
                    table.CheckConstraint("ck_food_items_preparation", "preparation IN ('raw','cooked','unknown')");
                    table.CheckConstraint("ck_food_items_protein_grams", "protein_grams IS NULL OR (protein_grams >= 0 AND protein_grams < 'Infinity'::numeric)");
                    table.CheckConstraint("ck_food_items_source", "data_source = 'usda' AND source_data_type IN ('Foundation','SR Legacy') AND length(btrim(source_food_id)) > 0 AND length(btrim(source_version)) > 0");
                });

            migrationBuilder.CreateTable(
                name: "food_item_portions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    food_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_portion_id = table.Column<string>(type: "text", nullable: false),
                    label = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    source_amount = table.Column<decimal>(type: "numeric", nullable: false),
                    gram_weight = table.Column<decimal>(type: "numeric", nullable: false),
                    source_portion = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_food_item_portions", x => x.id);
                    table.CheckConstraint("ck_food_item_portions_amount", "source_amount > 0 AND source_amount < 'Infinity'::numeric AND gram_weight > 0 AND gram_weight < 'Infinity'::numeric");
                    table.CheckConstraint("ck_food_item_portions_labels", "length(btrim(source_portion_id)) > 0 AND length(btrim(label)) > 0");
                    table.ForeignKey(
                        name: "fk_food_item_portions_food_item_id",
                        column: x => x.food_item_id,
                        principalTable: "food_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_food_item_portions_source_identity",
                table: "food_item_portions",
                columns: new[] { "food_item_id", "source_portion_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_food_items_name_id",
                table: "food_items",
                columns: new[] { "normalized_name", "id" });

            migrationBuilder.CreateIndex(
                name: "ux_food_items_source_identity",
                table: "food_items",
                columns: new[] { "data_source", "source_data_type", "source_version", "source_food_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                -- Match the importer's access order: parent before child. Lock before
                -- testing emptiness so a checked import cannot commit between the test
                -- and DROP, or deadlock against a child-first DROP lock.
                LOCK TABLE food_items, food_item_portions IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM food_items) OR EXISTS (SELECT 1 FROM food_item_portions) THEN
                        RAISE EXCEPTION 'Cannot remove the food catalogue while records exist.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "food_item_portions");

            migrationBuilder.DropTable(
                name: "food_items");
        }
    }
}
