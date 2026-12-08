using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartNutrition.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDietitianApplicationRejections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "dietitian_application_rejections",
                columns: table => new
                {
                    dietitian_profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rejected_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    rejected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_dietitian_application_rejections", x => x.dietitian_profile_id);
                    table.CheckConstraint("ck_dietitian_application_rejections_reason", "char_length(btrim(reason)) BETWEEN 1 AND 1000");
                    table.ForeignKey(
                        name: "fk_dietitian_application_rejections_dietitian_profiles",
                        column: x => x.dietitian_profile_id,
                        principalTable: "dietitian_profiles",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_dietitian_application_rejections_users_rejected_by",
                        column: x => x.rejected_by_user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "ix_dietitian_application_rejections_rejected_by_user_id",
                table: "dietitian_application_rejections",
                column: "rejected_by_user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "dietitian_application_rejections");
        }
    }
}
