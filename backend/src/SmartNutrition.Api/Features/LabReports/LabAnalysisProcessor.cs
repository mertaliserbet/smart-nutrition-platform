using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Relationships;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Features.LabReports;

public sealed class LabAnalysisProcessor(AppDbContext database, LabReportAccess access, ILabDocumentStorage storage,
    ILabExtractionClient extraction, IServiceScopeFactory scopes, TimeProvider clock, IOptions<LabGeminiOptions> gemini, LabConsentPolicy policy)
{
    // A lease outlives the complete 300s transport deadline. Expired processing rows
    // can be recovered on any host. AttemptCount fences an earlier, delayed process.
    internal static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(6);
    private const int MaximumAttempts = 3;

    public async Task<bool> ProcessNextAsync(CancellationToken token)
    {
        database.ChangeTracker.Clear(); var cutoff = clock.GetUtcNow() - LeaseDuration;
        var id = await database.LabProcessingJobs.AsNoTracking().Where(x => x.Status == "queued" || x.Status == "processing" && x.StartedAt < cutoff)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(token);
        if (id is null) return false;
        var claim = await ClaimAsync(id.Value, token);
        if (claim is null) return true;
        LabExtraction? result = null; string? error = null;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
        operation.CancelAfter(LabExtractionClient.RequestTimeout);
        var monitor = MonitorAsync(claim.Job.Id, claim.Job.AttemptCount, operation, token);
        try
        {
            // The claim reauthorizes immediately before storage resolution; only the
            // storage key captured from that authorized immutable record is used.
            await using var input = await storage.OpenAsync(claim.Document.StorageKey, operation.Token);
            if (!input.CanSeek || input.Length != claim.Document.SizeBytes) throw new LabExtractionException("conflict");
            var bytes = await LabHttp.Bytes(input, LabHttp.MaxFile, operation.Token);
            if (bytes.LongLength != claim.Document.SizeBytes || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(claim.Job.DocumentSha256, StringComparison.OrdinalIgnoreCase))
                throw new LabExtractionException("conflict");
            operation.Token.ThrowIfCancellationRequested();
            result = await extraction.ExtractAsync(bytes, claim.Document, operation.Token);
        }
        catch (LabExtractionException e) { error = e.Code; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { error = "processing_timeout"; }
        catch (Exception) when (!token.IsCancellationRequested) { error = "internal_error"; }
        finally { await operation.CancelAsync(); await monitor; }
        // On shutdown leave the durable attempt to expire. Do not turn host shutdown
        // into a user-visible cancellation or reset another process's attempt.
        token.ThrowIfCancellationRequested();
        await CompleteAsync(claim.Job.Id, claim.Job.AttemptCount, result, error, token);
        return true;
    }

    private sealed record Claim(LabProcessingJob Job, LabReportDocument Document);
    private async Task<Claim?> ClaimAsync(Guid id, CancellationToken token)
    {
        await using var tx = await database.Database.BeginTransactionAsync(token);
        var locked = await LockAsync(id, token);
        if (locked is null) return null;
        var (job, report) = locked.Value;
        if (job.Status != "queued" && !(job.Status == "processing" && job.StartedAt < clock.GetUtcNow() - LeaseDuration)) return null;
        var doc = await database.LabReportDocuments.AsNoTracking().SingleAsync(x => x.Id == job.DocumentId, token);
        if (!await Authorized(job, report, token)) End(job, "cancelled");
        else if (report.VersionNumber != job.InputVersionNumber || doc.Sha256 != job.DocumentSha256 || doc.LabReportId != report.Id) End(job, "failed", "conflict");
        else if (doc.Status != "clean" || doc.DeletedAt != null) End(job, "failed", "invalid_document");
        // An expired external request has an unknown billable outcome. Never send
        // it again during lease recovery; local isolated OCR keeps its recovery rule.
        else if (job.AttemptCount >= (policy.IsSynthetic && gemini.Value.Enabled ? 1 : MaximumAttempts)) End(job, "failed", "processing_timeout");
        else
        {
            job.Status = "processing"; job.AttemptCount++; job.StartedAt = RecordTime.Normalize(clock.GetUtcNow());
            await database.SaveChangesAsync(token); await tx.CommitAsync(token);
            return new(job, doc);
        }
        await database.SaveChangesAsync(token); await tx.CommitAsync(token); return null;
    }

    internal async Task CompleteAsync(Guid id, int attempt, LabExtraction? result, string? error, CancellationToken token)
    {
        database.ChangeTracker.Clear();
        await using var tx = await database.Database.BeginTransactionAsync(token);
        var locked = await LockAsync(id, token);
        if (locked is null) return;
        var (job, report) = locked.Value;
        if (job.Status != "processing" || job.AttemptCount != attempt) return;
        var doc = await database.LabReportDocuments.AsNoTracking().SingleAsync(x => x.Id == job.DocumentId, token);
        if (result is not null && error is null)
        {
            try { result = LabExtractionValidator.Parse(System.Text.Encoding.UTF8.GetBytes(result.Json), doc); }
            catch (LabExtractionException) { result = null; error = "internal_error"; }
        }
        if (!await Authorized(job, report, token)) End(job, "cancelled");
        else if (report.VersionNumber != job.InputVersionNumber || doc.Sha256 != job.DocumentSha256 || doc.LabReportId != report.Id) End(job, "failed", "conflict");
        else if (doc.Status != "clean" || doc.DeletedAt != null) End(job, "failed", "invalid_document");
        else if (error is not null || result is null) End(job, "failed", SafeError(error));
        else
        {
            job.ExtractionJson = result.Json; job.ParserVersion = result.ParserVersion;
            job.OcrVersion = result.OcrVersion; job.ModelVersion = result.ModelVersion;
            if (result.Coverage == "none" || result.Results.Count == 0) End(job, "failed", "unsupported_document_layout");
            else
            {
                // Complete AND explicitly approved partial extraction create drafts.
                // Previous accepted/excluded rows remain in immutable older snapshots.
                await database.LabResults.Where(x => x.LabReportId == report.Id).ExecuteDeleteAsync(token);
                database.LabResults.AddRange(result.Results);
                report.VersionNumber = checked(report.VersionNumber + 1); report.UpdatedAt = RecordTime.Normalize(clock.GetUtcNow());
                database.LabReportVersions.Add(new LabReportVersion
                {
                    LabReportId = report.Id, VersionNumber = report.VersionNumber, RecordedByUserId = job.RequestedByUserId,
                    CreatedAt = report.UpdatedAt, Reason = "analysis_completed",
                    SnapshotJson = JsonSerializer.Serialize(new LabReportSnapshot(report.LabName, report.CollectedAt, report.CollectedDate,
                        result.Results.Select(LabResultResponse.From).ToArray()), LabHttp.Json)
                });
                End(job, "succeeded");
            }
        }
        await database.SaveChangesAsync(token); await tx.CommitAsync(token);
    }

    private async Task<(LabProcessingJob Job, LabReport Report)?> LockAsync(Guid id, CancellationToken token)
    {
        var candidate = await database.LabProcessingJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
        if (candidate is null) return null; // Includes a completed purge.
        var client = await database.LabReports.Where(x => x.Id == candidate.LabReportId).Select(x => x.ClientId).SingleAsync(token);
        await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE id = {candidate.RequestedByUserId} FOR UPDATE").AsNoTracking().SingleAsync(token);
        await database.ClientProfiles.FromSqlInterpolated($"SELECT * FROM client_profiles WHERE id = {client} FOR UPDATE").AsNoTracking().SingleAsync(token);
        var profile = await database.DietitianProfiles.Where(x => x.UserId == candidate.RequestedByUserId).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(token);
        if (profile is { } profileId)
            await database.DietitianProfiles.FromSqlInterpolated($"SELECT * FROM dietitian_profiles WHERE id = {profileId} FOR UPDATE").AsNoTracking().SingleAsync(token);
        var report = await database.LabReports.FromSqlInterpolated($"SELECT * FROM lab_reports WHERE id = {candidate.LabReportId} FOR UPDATE").SingleAsync(token);
        // Purge may have deleted this job while this attempt waited for the client lock.
        var job = await database.LabProcessingJobs.FromSqlInterpolated($"SELECT * FROM lab_processing_jobs WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(token);
        return job is null ? null : (job, report);
    }

    private async Task<bool> Authorized(LabProcessingJob job, LabReport report, CancellationToken token)
    {
        if (report.DeletedAt != null) return false;
        var owner = await database.ClientProfiles.Where(x => x.Id == report.ClientId).Select(x => x.UserId).SingleAsync(token);
        return await database.DietitianClientRelationships.AnyAsync(x => x.Id == job.RelationshipId && x.ClientId == report.ClientId && x.Status == RelationshipStatus.Active &&
                database.DietitianProfiles.Any(p => p.Id == x.DietitianId && p.UserId == job.RequestedByUserId && p.IsVerified && p.User.IsEmailVerified && p.User.Role != UserRole.Admin), token) &&
            await access.ValidConsents(job.RelationshipId, owner).AnyAsync(x => x.Id == job.ConsentRecordId, token) &&
            await database.DataSharingPermissions.AnyAsync(x => x.RelationshipId == job.RelationshipId && x.Category == "lab_reports" && x.IsGranted && x.ConsentRecordId == job.ConsentRecordId, token) &&
            !await database.LabReportShares.AnyAsync(x => x.LabReportId == report.Id && x.RelationshipId == job.RelationshipId && !x.IsGranted, token);
    }
    private void End(LabProcessingJob job, string status, string? error = null)
    { job.Status = status; job.ErrorCode = error; job.CompletedAt = RecordTime.Normalize(clock.GetUtcNow()); }
    private static string SafeError(string? error) => error is "unsupported_document_layout" or "invalid_document" or "ocr_unavailable" or "processing_timeout" or "conflict" ? error : "internal_error";

    private async Task MonitorAsync(Guid id, int attempt, CancellationTokenSource operation, CancellationToken shutdown)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(operation.Token))
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (!await db.LabProcessingJobs.AnyAsync(x => x.Id == id && x.Status == "processing" && x.AttemptCount == attempt, operation.Token))
                { await operation.CancelAsync(); return; }
            }
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested || shutdown.IsCancellationRequested) { }
        catch (Exception) { await operation.CancelAsync(); }
    }
}

internal sealed class LabAnalysisWorker(IServiceScopeFactory scopes, LabConsentPolicy policy, IOptions<LabAnalysisOptions> options, IOptions<LabGeminiOptions> gemini,
    ILogger<LabAnalysisWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!policy.Available || !options.Value.Enabled && !(policy.IsSynthetic && gemini.Value.Enabled)) return;
        // U10 has one extraction slot; each host runs one sequential consumer.
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<LabAnalysisProcessor>().ProcessNextAsync(stoppingToken)) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception) { logger.LogError("Lab processing requires reconciliation on the next pass."); }
            try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }
}
