using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

internal static class LabReportModel
{
    internal static void Configure(ModelBuilder builder)
    {
        var reports = Row<LabReport>(builder, "lab_reports");
        reports.ToTable("lab_reports", t =>
        {
            t.HasCheckConstraint("ck_lab_reports_source", "source IN ('document','manual')");
            t.HasCheckConstraint("ck_lab_reports_version_dates", "version_number > 0 AND (collected_at IS NULL OR collected_date IS NULL) AND updated_at >= created_at");
        });
        reports.HasOne<ClientProfile>().WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.NoAction);
        reports.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.NoAction);
        reports.HasIndex(x => new { x.ClientId, x.CreatedAt, x.Id }).HasFilter("deleted_at IS NULL");
        reports.Property(x => x.LabName).HasMaxLength(200);

        var documents = Row<LabReportDocument>(builder, "lab_report_documents");
        documents.ToTable("lab_report_documents", t =>
        {
            t.HasCheckConstraint("ck_lab_documents_status", "status IN ('quarantined','clean','rejected','pending_deletion','deleted')");
            t.HasCheckConstraint("ck_lab_documents_content", "size_bytes > 0 AND size_bytes <= 20971520 AND media_type IN ('application/pdf','image/jpeg','image/png') AND (page_count IS NULL OR page_count BETWEEN 1 AND 20)");
            t.HasCheckConstraint("ck_lab_documents_deletion", "(status NOT IN ('pending_deletion','deleted') OR deleted_at IS NOT NULL) AND (purged_at IS NULL OR (status = 'deleted' AND deleted_at IS NOT NULL AND purged_at >= deleted_at))");
        });
        documents.HasOne<LabReport>().WithOne(x => x.Document).HasForeignKey<LabReportDocument>(x => x.LabReportId).OnDelete(DeleteBehavior.NoAction);
        documents.HasOne<User>().WithMany().HasForeignKey(x => x.UploadedByUserId).OnDelete(DeleteBehavior.NoAction);
        documents.HasIndex(x => x.StorageKey).IsUnique();
        documents.HasIndex(x => new { x.Status, x.DeletedAt });

        var shares = Row<LabReportShare>(builder, "lab_report_shares");
        shares.HasOne<LabReport>().WithMany().HasForeignKey(x => x.LabReportId).OnDelete(DeleteBehavior.NoAction);
        shares.HasOne<DietitianClientRelationship>().WithMany().HasForeignKey(x => x.RelationshipId).OnDelete(DeleteBehavior.NoAction);
        shares.HasIndex(x => new { x.LabReportId, x.RelationshipId }).IsUnique();
        shares.ToTable("lab_report_shares", t => t.HasCheckConstraint("ck_lab_shares_times", "updated_at >= created_at"));

        var versions = Row<LabReportVersion>(builder, "lab_report_versions");
        versions.HasOne<LabReport>().WithMany().HasForeignKey(x => x.LabReportId).OnDelete(DeleteBehavior.NoAction);
        versions.HasOne<User>().WithMany().HasForeignKey(x => x.RecordedByUserId).OnDelete(DeleteBehavior.NoAction);
        versions.HasIndex(x => new { x.LabReportId, x.VersionNumber }).IsUnique();
        versions.Property(x => x.SnapshotJson).HasColumnType("jsonb");
        versions.ToTable("lab_report_versions", t => t.HasCheckConstraint("ck_lab_versions_number", "version_number > 0"));

        var consents = Row<ConsentRecord>(builder, "consent_records");
        consents.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        consents.HasOne<DietitianClientRelationship>().WithMany().HasForeignKey(x => x.RelationshipId).OnDelete(DeleteBehavior.NoAction);
        consents.Property(x => x.PolicyVersion).HasMaxLength(100);
        consents.HasIndex(x => new { x.UserId, x.RelationshipId, x.RecordedAt });
        consents.ToTable("consent_records", t =>
        {
            t.HasCheckConstraint("ck_lab_consent_scope", "consent_type = 'lab_report_sharing' AND scope = 'relationship' AND granted");
            t.HasCheckConstraint("ck_lab_consent_time", "withdrawn_at IS NULL OR withdrawn_at >= recorded_at");
        });
    }

    internal static EntityTypeBuilder<T> Row<T>(ModelBuilder builder, string table) where T : class
    {
        var row = builder.Entity<T>(); row.ToTable(table); row.HasKey("Id");
        // Conventions are confined to this feature; existing mappings are untouched.
        foreach (var property in row.Metadata.GetProperties())
            row.Property(property.Name).HasColumnName(Regex.Replace(property.Name, "(?<=[a-z0-9])([A-Z])", "_$1").ToLowerInvariant());
        row.Property<Guid>("Id").ValueGeneratedNever();
        return row;
    }
}
