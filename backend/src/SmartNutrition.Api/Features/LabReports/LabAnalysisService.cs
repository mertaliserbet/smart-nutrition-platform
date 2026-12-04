using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

public sealed class LabAnalysisService(AppDbContext database, LabReportAccess access, LabConsentPolicy policy,
    IOptions<LabAnalysisOptions> options, TimeProvider clock, IOptions<LabGeminiOptions> gemini, LabSyntheticDocumentPolicy synthetic)
{
    internal async Task<LabProcessingJob> StartAsync(ProfileIdentity actor, Guid id, int expectedVersion, CancellationToken token)
    {
        await using var tx = await database.Database.BeginTransactionAsync(token);
        var report = await access.LockExpertReport(actor, id, token);
        var relationship = await access.ExpertRelationship(actor, report.ClientId, token);
        var consent = await database.DataSharingPermissions.Where(x => x.RelationshipId == relationship && x.Category == "lab_reports" && x.IsGranted)
            .Select(x => x.ConsentRecordId).SingleAsync(token) ?? throw new ResourceOperationException(403);
        if (report.VersionNumber != expectedVersion) throw new ResourceOperationException(409);
        var document = await database.LabReportDocuments.AsNoTracking().SingleOrDefaultAsync(x => x.LabReportId == id, token);
        if (document is null || document.Status != "clean" || document.DeletedAt != null) throw new ResourceOperationException(409);
        var existing = await database.LabProcessingJobs.AsNoTracking().SingleOrDefaultAsync(x => x.LabReportId == id && (x.Status == "queued" || x.Status == "processing"), token);
        if (existing is not null)
        {
            if (existing.RelationshipId != relationship || existing.InputVersionNumber != expectedVersion || existing.DocumentId != document.Id || existing.DocumentSha256 != document.Sha256 || existing.ConsentRecordId != consent)
                throw new ResourceOperationException(409);
            await tx.CommitAsync(token); return existing;
        }
        policy.Require();
        var useGemini = policy.IsSynthetic && gemini.Value.Enabled;
        if (!options.Value.Enabled && !useGemini) throw new ResourceOperationException(500);
        if (useGemini)
        {
            if (!synthetic.Allows(document) || document.SizeBytes > gemini.Value.MaximumFileBytes || (document.PageCount ?? 1) > gemini.Value.MaximumPages)
                throw new ResourceOperationException(422);
            // Serialize quota reservations across hosts, only for this short DB
            // transaction. No lock is held during storage or provider I/O.
            await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(641830271)", token);
            var now = clock.GetUtcNow(); var midnight = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
            var jobs = database.LabProcessingJobs.Where(x => x.CreatedAt >= midnight);
            if (await jobs.CountAsync(token) >= gemini.Value.ApplicationJobsPerDay ||
                await jobs.CountAsync(x => x.RequestedByUserId == actor.UserId, token) >= gemini.Value.UserJobsPerDay)
                throw new ResourceOperationException(429);
        }
        var job = new LabProcessingJob
        {
            LabReportId = id, DocumentId = document.Id, RequestedByUserId = actor.UserId, RelationshipId = relationship,
            ConsentRecordId = consent, InputVersionNumber = expectedVersion, DocumentSha256 = document.Sha256,
            CreatedAt = RecordTime.Normalize(clock.GetUtcNow())
        };
        database.LabProcessingJobs.Add(job);
        await database.SaveChangesAsync(token); await tx.CommitAsync(token);
        return job;
    }

    // Called only inside the caller's existing User -> ClientProfile write boundary.
    internal static Task<int> CancelAsync(IQueryable<LabProcessingJob> jobs, DateTimeOffset now, CancellationToken token) =>
        jobs.Where(x => x.Status == "queued" || x.Status == "processing").ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, "cancelled").SetProperty(x => x.CompletedAt, RecordTime.Normalize(now)).SetProperty(x => x.ErrorCode, (string?)null), token);
}
