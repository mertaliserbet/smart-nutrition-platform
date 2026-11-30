namespace SmartNutrition.Api.Features.LabReports;

public sealed class LabResult
{
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Guid LabReportId { get; internal set; }
    public int Position { get; internal set; }
    public string? TestCode { get; internal set; }
    public string? TestName { get; internal set; }
    public string? RawValue { get; internal set; }
    public decimal? Value { get; internal set; }
    public string? Comparator { get; internal set; }
    public string? RawUnit { get; internal set; }
    public string? Unit { get; internal set; }
    public string? RawReference { get; internal set; }
    public decimal? ReferenceLow { get; internal set; }
    public decimal? ReferenceHigh { get; internal set; }
    public string? SourceFlag { get; internal set; }
    public string Flag { get; internal set; } = "unknown";
    public DateOnly? SourceDate { get; internal set; }
    public DateTimeOffset? SourceAt { get; internal set; }
    public string? DateRaw { get; internal set; }
    public string DateKind { get; internal set; } = "unknown";
    public string Source { get; internal set; } = "pdf_text";
    public string ReviewStatus { get; internal set; } = "pending_review";
    public string? ReviewReason { get; internal set; }
    public string WarningsJson { get; internal set; } = "[]";
    public string SourceAnchorsJson { get; internal set; } = "[]";
}

public sealed class LabProcessingJob
{
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Guid LabReportId { get; internal set; }
    public Guid DocumentId { get; internal set; }
    public Guid RequestedByUserId { get; internal set; }
    public Guid RelationshipId { get; internal set; }
    public Guid ConsentRecordId { get; internal set; }
    public int InputVersionNumber { get; internal set; }
    public string DocumentSha256 { get; internal set; } = "";
    public string Status { get; internal set; } = "queued";
    public int AttemptCount { get; internal set; }
    public DateTimeOffset CreatedAt { get; internal set; }
    public DateTimeOffset? StartedAt { get; internal set; }
    public DateTimeOffset? CompletedAt { get; internal set; }
    public string? ErrorCode { get; internal set; }
    public string? ParserVersion { get; internal set; }
    public string? OcrVersion { get; internal set; }
    public string? ModelVersion { get; internal set; }
    public string? ExtractionJson { get; internal set; }
}

public sealed class LabReportVerification
{
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Guid LabReportVersionId { get; internal set; }
    public Guid VerifiedByUserId { get; internal set; }
    public Guid DietitianId { get; internal set; }
    public Guid RelationshipId { get; internal set; }
    public Guid ConsentRecordId { get; internal set; }
    public string? DocumentSha256 { get; internal set; }
    public DateTimeOffset CreatedAt { get; internal set; }
}

public sealed class LabInsight
{
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public Guid LabReportVersionId { get; internal set; }
    public Guid RelationshipId { get; internal set; }
    public Guid AuthorUserId { get; internal set; }
    public DateTimeOffset CreatedAt { get; internal set; }
    public string Summary { get; internal set; } = "";
    public string Method { get; internal set; } = "expert_note";
    public string? ModelVersion { get; internal set; }
    public string LimitationsJson { get; internal set; } = "[]";
}
