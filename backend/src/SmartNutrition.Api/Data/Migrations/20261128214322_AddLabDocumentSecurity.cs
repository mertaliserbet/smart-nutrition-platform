using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartNutrition.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddLabDocumentSecurity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_permissions_category",
                table: "data_sharing_permissions");

            migrationBuilder.CreateTable(
                name: "consent_records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    relationship_id = table.Column<Guid>(type: "uuid", nullable: false),
                    consent_type = table.Column<string>(type: "text", nullable: false),
                    scope = table.Column<string>(type: "text", nullable: false),
                    granted = table.Column<bool>(type: "boolean", nullable: false),
                    policy_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    policy_text_hash = table.Column<string>(type: "text", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    withdrawn_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_consent_records", x => x.id);
                    table.CheckConstraint("ck_lab_consent_scope", "consent_type = 'lab_report_sharing' AND scope = 'relationship' AND granted");
                    table.CheckConstraint("ck_lab_consent_time", "withdrawn_at IS NULL OR withdrawn_at >= recorded_at");
                    table.ForeignKey(
                        name: "FK_consent_records_dietitian_client_relationships_relationship~",
                        column: x => x.relationship_id,
                        principalTable: "dietitian_client_relationships",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_consent_records_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "lab_reports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    lab_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    collected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    collected_date = table.Column<DateOnly>(type: "date", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lab_reports", x => x.id);
                    table.CheckConstraint("ck_lab_reports_source", "source IN ('document','manual')");
                    table.CheckConstraint("ck_lab_reports_version_dates", "version_number > 0 AND (collected_at IS NULL OR collected_date IS NULL) AND updated_at >= created_at");
                    table.ForeignKey(
                        name: "FK_lab_reports_client_profiles_client_id",
                        column: x => x.client_id,
                        principalTable: "client_profiles",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_lab_reports_users_created_by_user_id",
                        column: x => x.created_by_user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "lab_report_documents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    uploaded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    original_file_name = table.Column<string>(type: "text", nullable: false),
                    media_type = table.Column<string>(type: "text", nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    sha256 = table.Column<string>(type: "text", nullable: false),
                    storage_key = table.Column<string>(type: "text", nullable: false),
                    page_count = table.Column<int>(type: "integer", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    purged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lab_report_documents", x => x.id);
                    table.CheckConstraint("ck_lab_documents_content", "size_bytes > 0 AND size_bytes <= 20971520 AND media_type IN ('application/pdf','image/jpeg','image/png') AND (page_count IS NULL OR page_count BETWEEN 1 AND 20)");
                    table.CheckConstraint("ck_lab_documents_deletion", "(status NOT IN ('pending_deletion','deleted') OR deleted_at IS NOT NULL) AND (purged_at IS NULL OR (status = 'deleted' AND deleted_at IS NOT NULL AND purged_at >= deleted_at))");
                    table.CheckConstraint("ck_lab_documents_status", "status IN ('quarantined','clean','rejected','pending_deletion','deleted')");
                    table.ForeignKey(
                        name: "FK_lab_report_documents_lab_reports_lab_report_id",
                        column: x => x.lab_report_id,
                        principalTable: "lab_reports",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_lab_report_documents_users_uploaded_by_user_id",
                        column: x => x.uploaded_by_user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "lab_report_shares",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    relationship_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_granted = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lab_report_shares", x => x.id);
                    table.CheckConstraint("ck_lab_shares_times", "updated_at >= created_at");
                    table.ForeignKey(
                        name: "FK_lab_report_shares_dietitian_client_relationships_relationsh~",
                        column: x => x.relationship_id,
                        principalTable: "dietitian_client_relationships",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_lab_report_shares_lab_reports_lab_report_id",
                        column: x => x.lab_report_id,
                        principalTable: "lab_reports",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "lab_report_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    snapshot_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lab_report_versions", x => x.id);
                    table.CheckConstraint("ck_lab_versions_number", "version_number > 0");
                    table.ForeignKey(
                        name: "FK_lab_report_versions_lab_reports_lab_report_id",
                        column: x => x.lab_report_id,
                        principalTable: "lab_reports",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_lab_report_versions_users_recorded_by_user_id",
                        column: x => x.recorded_by_user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_data_sharing_permissions_consent_record_id",
                table: "data_sharing_permissions",
                column: "consent_record_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_permissions_category",
                table: "data_sharing_permissions",
                sql: "(category IN ('nutrition_plans','meal_logs','body_measurements','client_tasks','water_logs') AND consent_record_id IS NULL) OR (category = 'lab_reports' AND (NOT is_granted OR consent_record_id IS NOT NULL))");

            migrationBuilder.CreateIndex(
                name: "IX_consent_records_relationship_id",
                table: "consent_records",
                column: "relationship_id");

            migrationBuilder.CreateIndex(
                name: "IX_consent_records_user_id_relationship_id_recorded_at",
                table: "consent_records",
                columns: new[] { "user_id", "relationship_id", "recorded_at" });

            migrationBuilder.CreateIndex(
                name: "IX_lab_report_documents_lab_report_id",
                table: "lab_report_documents",
                column: "lab_report_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_lab_report_documents_status_deleted_at",
                table: "lab_report_documents",
                columns: new[] { "status", "deleted_at" });

            migrationBuilder.CreateIndex(
                name: "IX_lab_report_documents_storage_key",
                table: "lab_report_documents",
                column: "storage_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_lab_report_documents_uploaded_by_user_id",
                table: "lab_report_documents",
                column: "uploaded_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_lab_report_shares_lab_report_id_relationship_id",
                table: "lab_report_shares",
                columns: new[] { "lab_report_id", "relationship_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_lab_report_shares_relationship_id",
                table: "lab_report_shares",
                column: "relationship_id");

            migrationBuilder.CreateIndex(
                name: "IX_lab_report_versions_lab_report_id_version_number",
                table: "lab_report_versions",
                columns: new[] { "lab_report_id", "version_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_lab_report_versions_recorded_by_user_id",
                table: "lab_report_versions",
                column: "recorded_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_lab_reports_client_id_created_at_id",
                table: "lab_reports",
                columns: new[] { "client_id", "created_at", "id" },
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_lab_reports_created_by_user_id",
                table: "lab_reports",
                column: "created_by_user_id");

            migrationBuilder.AddForeignKey(
                name: "fk_permissions_consent_record_id",
                table: "data_sharing_permissions",
                column: "consent_record_id",
                principalTable: "consent_records",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM lab_reports) OR EXISTS (SELECT 1 FROM consent_records)
                       OR EXISTS (SELECT 1 FROM data_sharing_permissions WHERE category = 'lab_reports') THEN
                        RAISE EXCEPTION 'Cannot remove laboratory security while records exist.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropForeignKey(
                name: "fk_permissions_consent_record_id",
                table: "data_sharing_permissions");

            migrationBuilder.DropTable(
                name: "consent_records");

            migrationBuilder.DropTable(
                name: "lab_report_documents");

            migrationBuilder.DropTable(
                name: "lab_report_shares");

            migrationBuilder.DropTable(
                name: "lab_report_versions");

            migrationBuilder.DropTable(
                name: "lab_reports");

            migrationBuilder.DropIndex(
                name: "IX_data_sharing_permissions_consent_record_id",
                table: "data_sharing_permissions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_permissions_category",
                table: "data_sharing_permissions");

            migrationBuilder.AddCheckConstraint(
                name: "ck_permissions_category",
                table: "data_sharing_permissions",
                sql: "category IN ('nutrition_plans','meal_logs','body_measurements','client_tasks','water_logs') AND consent_record_id IS NULL");
        }
    }
}
