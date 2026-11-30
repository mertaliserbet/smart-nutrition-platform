using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartNutrition.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFoodAnalyses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "food_analyses",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    model_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    prompt_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    image_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    image_width = table.Column<int>(type: "integer", nullable: false),
                    image_height = table.Column<int>(type: "integer", nullable: false),
                    result = table.Column<string>(type: "jsonb", nullable: true),
                    error_code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    provider_status_code = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_food_analyses", x => x.id);
                    table.CheckConstraint("ck_food_analyses_image", "image_sha256 ~ '^[0-9a-f]{64}$' AND image_width BETWEEN 1 AND 1600 AND image_height BETWEEN 1 AND 1600");
                    table.CheckConstraint("ck_food_analyses_provider_status", "provider_status_code IS NULL OR (status = 'failed' AND provider_status_code BETWEEN 400 AND 599)");
                    table.CheckConstraint("ck_food_analyses_result", "(status IN ('pending','processing') AND completed_at IS NULL AND result IS NULL AND error_code IS NULL) OR (status = 'completed' AND completed_at IS NOT NULL AND result IS NOT NULL AND error_code IS NULL) OR (status = 'failed' AND completed_at IS NOT NULL AND result IS NULL AND error_code IS NOT NULL)");
                    table.CheckConstraint("ck_food_analyses_state", "status IN ('pending','processing','completed','failed')");
                    table.CheckConstraint("ck_food_analyses_time", "expires_at > created_at AND (completed_at IS NULL OR completed_at >= created_at)");
                    table.ForeignKey(
                        name: "fk_food_analyses_client_id",
                        column: x => x.client_id,
                        principalTable: "client_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_food_analyses_client_created_at",
                table: "food_analyses",
                columns: new[] { "client_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_food_analyses_created_at",
                table: "food_analyses",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ux_food_analyses_active_client",
                table: "food_analyses",
                column: "client_id",
                unique: true,
                filter: "status IN ('pending','processing')");

            migrationBuilder.CreateIndex(
                name: "ux_food_analyses_request",
                table: "food_analyses",
                columns: new[] { "client_id", "request_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE food_analyses IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM food_analyses) THEN
                        RAISE EXCEPTION 'Cannot remove food analyses while records exist.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "food_analyses");
        }
    }
}
