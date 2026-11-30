using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

internal static class LabAnalysisModel
{
    internal static void Configure(ModelBuilder builder)
    {
        var results = LabReportModel.Row<LabResult>(builder, "lab_results");
        results.HasOne<LabReport>().WithMany().HasForeignKey(x => x.LabReportId).OnDelete(DeleteBehavior.NoAction);
        results.HasIndex(x => new { x.LabReportId, x.Position }).IsUnique();
        foreach (var name in new[] { "TestCode", "TestName", "Unit" }) results.Property<string>(name).HasMaxLength(200);
        foreach (var name in new[] { "RawValue", "RawUnit", "RawReference", "SourceFlag", "DateRaw", "ReviewReason" }) results.Property<string>(name).HasMaxLength(2000);
        foreach (var name in new[] { "Value", "ReferenceLow", "ReferenceHigh" }) results.Property<decimal?>(name).HasColumnType("numeric");
        results.Property(x => x.WarningsJson).HasColumnName("warnings").HasColumnType("jsonb");
        results.Property(x => x.SourceAnchorsJson).HasColumnName("source_anchors").HasColumnType("jsonb");
        results.ToTable("lab_results", t =>
        {
            t.HasCheckConstraint("ck_lab_results_position", "position >= 0 AND position < 1000");
            t.HasCheckConstraint("ck_lab_results_codes", "source IN ('pdf_text','ocr','manual') AND review_status IN ('pending_review','accepted','excluded') AND flag IN ('low','normal','high','unknown') AND date_kind IN ('collection','result','unknown') AND (comparator IS NULL OR comparator IN ('equal','less_than','less_than_or_equal','greater_than','greater_than_or_equal'))");
            t.HasCheckConstraint("ck_lab_results_dates", "source_at IS NULL OR source_date IS NULL");
            t.HasCheckConstraint("ck_lab_results_review", "(review_status <> 'accepted' OR (test_name IS NOT NULL AND raw_value IS NOT NULL AND length(btrim(test_name)) > 0 AND length(btrim(raw_value)) > 0)) AND (review_status <> 'excluded' OR (review_reason IS NOT NULL AND length(btrim(review_reason)) > 0))");
            t.HasCheckConstraint("ck_lab_results_arrays", "jsonb_typeof(warnings) = 'array' AND jsonb_typeof(source_anchors) = 'array'");
            t.HasCheckConstraint("ck_lab_results_finite", "(value IS NULL OR value NOT IN ('NaN'::numeric,'Infinity'::numeric,'-Infinity'::numeric)) AND (reference_low IS NULL OR reference_low NOT IN ('NaN'::numeric,'Infinity'::numeric,'-Infinity'::numeric)) AND (reference_high IS NULL OR reference_high NOT IN ('NaN'::numeric,'Infinity'::numeric,'-Infinity'::numeric))");
        });

        builder.Entity<LabReportDocument>().HasAlternateKey(x => new { x.LabReportId, x.Id });
        builder.Entity<LabReportVersion>().HasAlternateKey(x => new { x.LabReportId, x.VersionNumber });
        var jobs = LabReportModel.Row<LabProcessingJob>(builder, "lab_processing_jobs");
        jobs.HasOne<LabReport>().WithMany().HasForeignKey(x => x.LabReportId).OnDelete(DeleteBehavior.NoAction);
        jobs.HasOne<LabReportDocument>().WithMany().HasForeignKey(x => new { x.LabReportId, x.DocumentId }).HasPrincipalKey(x => new { x.LabReportId, x.Id }).OnDelete(DeleteBehavior.NoAction);
        jobs.HasOne<LabReportVersion>().WithMany().HasForeignKey(x => new { x.LabReportId, x.InputVersionNumber }).HasPrincipalKey(x => new { x.LabReportId, x.VersionNumber }).OnDelete(DeleteBehavior.NoAction);
        jobs.HasOne<User>().WithMany().HasForeignKey(x => x.RequestedByUserId).OnDelete(DeleteBehavior.NoAction);
        jobs.HasOne<DietitianClientRelationship>().WithMany().HasForeignKey(x => x.RelationshipId).OnDelete(DeleteBehavior.NoAction);
        jobs.HasOne<ConsentRecord>().WithMany().HasForeignKey(x => x.ConsentRecordId).OnDelete(DeleteBehavior.NoAction);
        jobs.HasIndex(x => x.LabReportId).IsUnique().HasFilter("status IN ('queued','processing')");
        jobs.HasIndex(x => new { x.Status, x.CreatedAt, x.Id });
        jobs.HasIndex(x => new { x.LabReportId, x.CreatedAt, x.Id });
        jobs.Property(x => x.ExtractionJson).HasColumnType("jsonb");
        jobs.ToTable("lab_processing_jobs", t =>
        {
            t.HasCheckConstraint("ck_lab_jobs_status", "status IN ('queued','processing','succeeded','failed','cancelled')");
            t.HasCheckConstraint("ck_lab_jobs_input", "input_version_number > 0 AND attempt_count >= 0 AND document_sha256 ~ '^[a-f0-9]{64}$'");
            t.HasCheckConstraint("ck_lab_jobs_times", "(started_at IS NULL OR started_at >= created_at) AND (completed_at IS NULL OR completed_at >= created_at)");
            t.HasCheckConstraint("ck_lab_jobs_state", "(status = 'queued' AND completed_at IS NULL AND error_code IS NULL) OR (status = 'processing' AND started_at IS NOT NULL AND attempt_count > 0 AND completed_at IS NULL AND error_code IS NULL) OR (status = 'succeeded' AND completed_at IS NOT NULL AND started_at IS NOT NULL AND extraction_json IS NOT NULL AND error_code IS NULL) OR (status = 'failed' AND completed_at IS NOT NULL AND error_code IS NOT NULL) OR (status = 'cancelled' AND completed_at IS NOT NULL AND error_code IS NULL)");
            t.HasCheckConstraint("ck_lab_jobs_error", "error_code IS NULL OR error_code IN ('unsupported_document_layout','invalid_document','ocr_unavailable','processing_timeout','conflict','internal_error')");
        });

        var verifications = LabReportModel.Row<LabReportVerification>(builder, "lab_report_verifications");
        verifications.HasOne<LabReportVersion>().WithMany().HasForeignKey(x => x.LabReportVersionId).OnDelete(DeleteBehavior.NoAction);
        verifications.HasIndex(x => x.LabReportVersionId).IsUnique();
        verifications.HasOne<User>().WithMany().HasForeignKey(x => x.VerifiedByUserId).OnDelete(DeleteBehavior.NoAction);
        verifications.HasOne<DietitianProfile>().WithMany().HasForeignKey(x => x.DietitianId).OnDelete(DeleteBehavior.NoAction);
        verifications.HasOne<DietitianClientRelationship>().WithMany().HasForeignKey(x => x.RelationshipId).OnDelete(DeleteBehavior.NoAction);
        verifications.HasOne<ConsentRecord>().WithMany().HasForeignKey(x => x.ConsentRecordId).OnDelete(DeleteBehavior.NoAction);
        var insights = LabReportModel.Row<LabInsight>(builder, "lab_insights");
        insights.HasOne<LabReportVersion>().WithMany().HasForeignKey(x => x.LabReportVersionId).OnDelete(DeleteBehavior.NoAction);
        insights.HasOne<DietitianClientRelationship>().WithMany().HasForeignKey(x => x.RelationshipId).OnDelete(DeleteBehavior.NoAction);
        insights.HasOne<User>().WithMany().HasForeignKey(x => x.AuthorUserId).OnDelete(DeleteBehavior.NoAction);
        insights.HasIndex(x => new { x.LabReportVersionId, x.RelationshipId, x.CreatedAt, x.Id });
        insights.Property(x => x.Summary).HasMaxLength(8000);
        insights.Property(x => x.LimitationsJson).HasColumnName("limitations").HasColumnType("jsonb");
        insights.ToTable("lab_insights", t => t.HasCheckConstraint("ck_lab_insights_method", "method IN ('expert_note','reference_rules') AND (method <> 'reference_rules' OR model_version IS NULL) AND jsonb_typeof(limitations) = 'array'"));
    }
}
