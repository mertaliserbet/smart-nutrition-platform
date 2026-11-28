using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

public sealed class LabReport
{
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Guid ClientId { get; internal set; }
    public Guid CreatedByUserId { get; internal set; }
    public string Source { get; internal set; } = "document";
    public string? LabName { get; internal set; }
    public DateTimeOffset? CollectedAt { get; internal set; }
    public DateOnly? CollectedDate { get; internal set; }
    public DateTimeOffset CreatedAt { get; internal set; }
    public DateTimeOffset UpdatedAt { get; internal set; }
    public int VersionNumber { get; internal set; } = 1;
    public DateTimeOffset? DeletedAt { get; internal set; }
    public LabReportDocument? Document { get; internal set; }
}

public sealed class LabReportDocument
{
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Guid LabReportId { get; internal set; }
    public Guid UploadedByUserId { get; internal set; }
    public string OriginalFileName { get; internal set; } = "";
    public string MediaType { get; internal set; } = "";
    public long SizeBytes { get; internal set; }
    public string Sha256 { get; internal set; } = "";
    public string StorageKey { get; internal set; } = "";
    public int? PageCount { get; internal set; }
    public string Status { get; internal set; } = "quarantined";
    public DateTimeOffset CreatedAt { get; internal set; }
    // This durable pending_deletion row is also the cleanup queue. It survives failures/restarts.
    public DateTimeOffset? DeletedAt { get; internal set; }
    public DateTimeOffset? PurgedAt { get; internal set; }
}

public sealed class LabReportShare
{
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Guid LabReportId { get; internal set; }
    public Guid RelationshipId { get; internal set; }
    public bool IsGranted { get; internal set; }
    public DateTimeOffset CreatedAt { get; internal set; }
    public DateTimeOffset UpdatedAt { get; internal set; }
}

public sealed class LabReportVersion
{
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Guid LabReportId { get; internal set; }
    public int VersionNumber { get; internal set; }
    public Guid RecordedByUserId { get; internal set; }
    public DateTimeOffset CreatedAt { get; internal set; }
    public string Reason { get; internal set; } = "document_uploaded";
    public string SnapshotJson { get; internal set; } = "{}";
}

public sealed class ConsentRecord
{
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Guid UserId { get; internal set; }
    public Guid RelationshipId { get; internal set; }
    public string ConsentType { get; internal set; } = "lab_report_sharing";
    public string Scope { get; internal set; } = "relationship";
    public bool Granted { get; internal set; } = true;
    public string PolicyVersion { get; internal set; } = "";
    public string PolicyTextHash { get; internal set; } = "";
    public DateTimeOffset RecordedAt { get; internal set; }
    public DateTimeOffset? WithdrawnAt { get; internal set; }
}
