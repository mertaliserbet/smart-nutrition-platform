using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartNutrition.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddLabAnalysisProcessing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_lab_report_versions_lab_report_id_version_number",
                table: "lab_report_versions",
                columns: new[] { "lab_report_id", "version_number" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_lab_report_documents_lab_report_id_id",
                table: "lab_report_documents",
                columns: new[] { "lab_report_id", "id" });

            migrationBuilder.CreateTable(
                name: "lab_insights",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_report_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    relationship_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    summary = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    method = table.Column<string>(type: "text", nullable: false),
                    model_version = table.Column<string>(type: "text", nullable: true),
                    limitations = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lab_insights", x => x.id);
                    table.CheckConstraint("ck_lab_insights_method", "method IN ('expert_note','reference_rules') AND (method <> 'reference_rules' OR model_version IS NULL) AND jsonb_typeof(limitations) = 'array'");
                    table.ForeignKey(
                        name: "FK_lab_insights_dietitian_client_relationships_relationship_id",
                        column: x => x.relationship_id,
                        principalTable: "dietitian_client_relationships",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_lab_insights_lab_report_versions_lab_report_version_id",
                        column: x => x.lab_report_version_id,
                        principalTable: "lab_report_versions",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_lab_insights_users_author_user_id",
                        column: x => x.author_user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "lab_processing_jobs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    relationship_id = table.Column<Guid>(type: "uuid", nullable: false),
                    consent_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    input_version_number = table.Column<int>(type: "integer", nullable: false),
                    document_sha256 = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    error_code = table.Column<string>(type: "text", nullable: true),
                    parser_version = table.Column<string>(type: "text", nullable: true),
                    ocr_version = table.Column<string>(type: "text", nullable: true),
                    model_version = table.Column<string>(type: "text", nullable: true),
                    extraction_json = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lab_processing_jobs", x => x.id);
                    table.CheckConstraint("ck_lab_jobs_error", "error_code IS NULL OR error_code IN ('unsupported_document_layout','invalid_document','ocr_unavailable','processing_timeout','conflict','internal_error')");
                    table.CheckConstraint("ck_lab_jobs_input", "input_version_number > 0 AND attempt_count >= 0 AND document_sha256 ~ '^[a-f0-9]{64}$'");
                    table.CheckConstraint("ck_lab_jobs_state", "(status = 'queued' AND completed_at IS NULL AND error_code IS NULL) OR (status = 'processing' AND started_at IS NOT NULL AND attempt_count > 0 AND completed_at IS NULL AND error_code IS NULL) OR (status = 'succeeded' AND completed_at IS NOT NULL AND started_at IS NOT NULL AND extraction_json IS NOT NULL AND error_code IS NULL) OR (status = 'failed' AND completed_at IS NOT NULL AND error_code IS NOT NULL) OR (status = 'cancelled' AND completed_at IS NOT NULL AND error_code IS NULL)");
                    table.CheckConstraint("ck_lab_jobs_status", "status IN ('queued','processing','succeeded','failed','cancelled')");
                    table.CheckConstraint("ck_lab_jobs_times", "(started_at IS NULL OR started_at >= created_at) AND (completed_at IS NULL OR completed_at >= created_at)");
                    table.ForeignKey(
                        name: "FK_lab_processing_jobs_consent_records_consent_record_id",
                        column: x => x.consent_record_id,
                        principalTable: "consent_records",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_lab_processing_jobs_dietitian_client_relationships_relation~",
                        column: x => x.relationship_id,
                        principalTable: "dietitian_client_relationships",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_lab_processing_jobs_lab_report_documents_lab_report_id_docu~",
                        columns: x => new { x.lab_report_id, x.document_id },
                        principalTable: "lab_report_documents",
                        principalColumns: new[] { "lab_report_id", "id" });
                    table.ForeignKey(
                        name: "FK_lab_processing_jobs_lab_report_versions_lab_report_id_input~",
                        columns: x => new { x.lab_report_id, x.input_version_number },
                        principalTable: "lab_report_versions",
                        principalColumns: new[] { "lab_report_id", "version_number" });
                    table.ForeignKey(
                        name: "FK_lab_processing_jobs_lab_reports_lab_report_id",
                        column: x => x.lab_report_id,
                        principalTable: "lab_reports",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_lab_processing_jobs_users_requested_by_user_id",
                        column: x => x.requested_by_user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "lab_report_verifications",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_report_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    verified_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dietitian_id = table.Column<Guid>(type: "uuid", nullable: false),
                    relationship_id = table.Column<Guid>(type: "uuid", nullable: false),
                    consent_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_sha256 = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lab_report_verifications", x => x.id);
                    table.ForeignKey(
                        name: "FK_lab_report_verifications_consent_records_consent_record_id",
                        column: x => x.consent_record_id,
                        principalTable: "consent_records",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_lab_report_verifications_dietitian_client_relationships_rel~",
                        column: x => x.relationship_id,
                        principalTable: "dietitian_client_relationships",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_lab_report_verifications_dietitian_profiles_dietitian_id",
                        column: x => x.dietitian_id,
                        principalTable: "dietitian_profiles",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_lab_report_verifications_lab_report_versions_lab_report_ver~",
                        column: x => x.lab_report_version_id,
                        principalTable: "lab_report_versions",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_lab_report_verifications_users_verified_by_user_id",
                        column: x => x.verified_by_user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "lab_results",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    lab_report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    test_code = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    test_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    raw_value = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    value = table.Column<decimal>(type: "numeric", nullable: true),
                    comparator = table.Column<string>(type: "text", nullable: true),
                    raw_unit = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    unit = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    raw_reference = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    reference_low = table.Column<decimal>(type: "numeric", nullable: true),
                    reference_high = table.Column<decimal>(type: "numeric", nullable: true),
                    source_flag = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    flag = table.Column<string>(type: "text", nullable: false),
                    source_date = table.Column<DateOnly>(type: "date", nullable: true),
                    source_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    date_raw = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    date_kind = table.Column<string>(type: "text", nullable: false),
                    source = table.Column<string>(type: "text", nullable: false),
                    review_status = table.Column<string>(type: "text", nullable: false),
                    review_reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    warnings = table.Column<string>(type: "jsonb", nullable: false),
                    source_anchors = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lab_results", x => x.id);
                    table.CheckConstraint("ck_lab_results_arrays", "jsonb_typeof(warnings) = 'array' AND jsonb_typeof(source_anchors) = 'array'");
                    table.CheckConstraint("ck_lab_results_codes", "source IN ('pdf_text','ocr','manual') AND review_status IN ('pending_review','accepted','excluded') AND flag IN ('low','normal','high','unknown') AND date_kind IN ('collection','result','unknown') AND (comparator IS NULL OR comparator IN ('equal','less_than','less_than_or_equal','greater_than','greater_than_or_equal'))");
                    table.CheckConstraint("ck_lab_results_dates", "source_at IS NULL OR source_date IS NULL");
                    table.CheckConstraint("ck_lab_results_finite", "(value IS NULL OR value NOT IN ('NaN'::numeric,'Infinity'::numeric,'-Infinity'::numeric)) AND (reference_low IS NULL OR reference_low NOT IN ('NaN'::numeric,'Infinity'::numeric,'-Infinity'::numeric)) AND (reference_high IS NULL OR reference_high NOT IN ('NaN'::numeric,'Infinity'::numeric,'-Infinity'::numeric))");
                    table.CheckConstraint("ck_lab_results_position", "position >= 0 AND position < 1000");
                    table.CheckConstraint("ck_lab_results_review", "(review_status <> 'accepted' OR (test_name IS NOT NULL AND raw_value IS NOT NULL AND length(btrim(test_name)) > 0 AND length(btrim(raw_value)) > 0)) AND (review_status <> 'excluded' OR (review_reason IS NOT NULL AND length(btrim(review_reason)) > 0))");
                    table.ForeignKey(
                        name: "FK_lab_results_lab_reports_lab_report_id",
                        column: x => x.lab_report_id,
                        principalTable: "lab_reports",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_lab_insights_author_user_id",
                table: "lab_insights",
                column: "author_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_lab_insights_lab_report_version_id_relationship_id_created_~",
                table: "lab_insights",
                columns: new[] { "lab_report_version_id", "relationship_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_lab_insights_relationship_id",
                table: "lab_insights",
                column: "relationship_id");

            migrationBuilder.CreateIndex(
                name: "IX_lab_processing_jobs_consent_record_id",
                table: "lab_processing_jobs",
                column: "consent_record_id");

            migrationBuilder.CreateIndex(
                name: "IX_lab_processing_jobs_lab_report_id",
                table: "lab_processing_jobs",
                column: "lab_report_id",
                unique: true,
                filter: "status IN ('queued','processing')");

            migrationBuilder.CreateIndex(
                name: "IX_lab_processing_jobs_lab_report_id_created_at_id",
                table: "lab_processing_jobs",
                columns: new[] { "lab_report_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_lab_processing_jobs_lab_report_id_document_id",
                table: "lab_processing_jobs",
                columns: new[] { "lab_report_id", "document_id" });

            migrationBuilder.CreateIndex(
                name: "IX_lab_processing_jobs_lab_report_id_input_version_number",
                table: "lab_processing_jobs",
                columns: new[] { "lab_report_id", "input_version_number" });

            migrationBuilder.CreateIndex(
                name: "IX_lab_processing_jobs_relationship_id",
                table: "lab_processing_jobs",
                column: "relationship_id");

            migrationBuilder.CreateIndex(
                name: "IX_lab_processing_jobs_requested_by_user_id",
                table: "lab_processing_jobs",
                column: "requested_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_lab_processing_jobs_status_created_at_id",
                table: "lab_processing_jobs",
                columns: new[] { "status", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_lab_report_verifications_consent_record_id",
                table: "lab_report_verifications",
                column: "consent_record_id");

            migrationBuilder.CreateIndex(
                name: "IX_lab_report_verifications_dietitian_id",
                table: "lab_report_verifications",
                column: "dietitian_id");

            migrationBuilder.CreateIndex(
                name: "IX_lab_report_verifications_lab_report_version_id",
                table: "lab_report_verifications",
                column: "lab_report_version_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_lab_report_verifications_relationship_id",
                table: "lab_report_verifications",
                column: "relationship_id");

            migrationBuilder.CreateIndex(
                name: "IX_lab_report_verifications_verified_by_user_id",
                table: "lab_report_verifications",
                column: "verified_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_lab_results_lab_report_id_position",
                table: "lab_results",
                columns: new[] { "lab_report_id", "position" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE lab_results, lab_processing_jobs, lab_report_verifications, lab_insights IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM lab_results) OR EXISTS (SELECT 1 FROM lab_processing_jobs)
                       OR EXISTS (SELECT 1 FROM lab_report_verifications) OR EXISTS (SELECT 1 FROM lab_insights) THEN
                        RAISE EXCEPTION 'Cannot remove laboratory processing while records exist.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropTable(
                name: "lab_insights");

            migrationBuilder.DropTable(
                name: "lab_processing_jobs");

            migrationBuilder.DropTable(
                name: "lab_report_verifications");

            migrationBuilder.DropTable(
                name: "lab_results");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_lab_report_versions_lab_report_id_version_number",
                table: "lab_report_versions");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_lab_report_documents_lab_report_id_id",
                table: "lab_report_documents");
        }
    }
}
