using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

public enum LabDocumentScanResult { Unavailable, Clean, Rejected }
public interface ILabDocumentScanner
{
    Task<bool> IsReadyAsync(CancellationToken token) => Task.FromResult(false);
    Task<LabDocumentScanResult> ScanAsync(Stream content, CancellationToken token);
}
// Intentionally no synthetic success implementation in application code. A reviewed private
// malware/content scanner must replace this service before any real deployment can serve files.
public sealed class UnavailableLabDocumentScanner : ILabDocumentScanner
{
    public Task<LabDocumentScanResult> ScanAsync(Stream content, CancellationToken token) => Task.FromResult(LabDocumentScanResult.Unavailable);
}

public sealed class LabDocumentMaintenance(AppDbContext database, ILabDocumentStorage storage, ILabDocumentScanner scanner,
    TimeProvider clock, ILogger<LabDocumentMaintenance> logger)
{
    public async Task RunAsync(CancellationToken token)
    {
        var deletes = await database.LabReportDocuments.AsNoTracking().Where(x => x.Status == "pending_deletion")
            .OrderBy(x => x.DeletedAt).Select(x => x.Id).ToArrayAsync(token);
        foreach (var id in deletes)
        {
            try { await PurgeAsync(id, token); }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                database.ChangeTracker.Clear();
                logger.LogError("Lab document cleanup requires retry for resource {ResourceId}.", id);
            }
        }
        // A manual report has no document row to carry the cleanup queue. Its report
        // tombstone is durable too, so health-data cleanup still retries after restart.
        var manualDeletes = await database.LabReports.AsNoTracking().Where(x => x.DeletedAt != null &&
            !database.LabReportDocuments.Any(d => d.LabReportId == x.Id) &&
            (database.LabReportVersions.Any(v => v.LabReportId == x.Id) || database.LabResults.Any(r => r.LabReportId == x.Id) || x.LabName != null || x.CollectedAt != null || x.CollectedDate != null))
            .Select(x => x.Id).Take(100).ToArrayAsync(token);
        foreach (var id in manualDeletes)
        {
            try { await PurgeManualAsync(id, token); }
            catch (Exception) when (!token.IsCancellationRequested) { database.ChangeTracker.Clear(); logger.LogError("Lab report cleanup requires retry for resource {ResourceId}.", id); }
        }
        // Includes upload failures and process crashes before the report transaction commits.
        try
        {
            await storage.SweepTemporaryAsync(clock.GetUtcNow(), token);
            if (storage is LocalLabDocumentStorage local)
                foreach (var key in local.OrphansOlderThan(clock.GetUtcNow()))
                    if (!await database.LabReportDocuments.AnyAsync(x => x.StorageKey == key, token)) await storage.DeleteAsync(key, token);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        { logger.LogWarning("Lab temporary document cleanup requires retry."); }
        // Cleanup has priority over new scans. One slow scanner cannot postpone a later
        // cleanup pass indefinitely; each pass and scanner call have independent bounds.
        var scans = await database.LabReportDocuments.AsNoTracking().Where(x => x.Status == "quarantined" && x.DeletedAt == null)
            .OrderBy(x => x.CreatedAt).Select(x => x.Id).Take(20).ToArrayAsync(token);
        foreach (var id in scans)
        {
            try { await ScanAsync(id, token); }
            catch (Exception) when (!token.IsCancellationRequested) { logger.LogWarning("Lab document scan unavailable for resource {ResourceId}.", id); }
        }
    }

    public async Task ScanAsync(Guid documentId, CancellationToken token)
    {
        var candidate = await database.LabReportDocuments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == documentId && x.Status == "quarantined" && x.DeletedAt == null, token);
        if (candidate is null) return;
        LabDocumentScanResult outcome;
        await using (var input = await storage.OpenAsync(candidate.StorageKey, token))
        {
            if (input.Length != candidate.SizeBytes || !Convert.ToHexString(await SHA256.HashDataAsync(input, token)).Equals(candidate.Sha256, StringComparison.OrdinalIgnoreCase))
                outcome = LabDocumentScanResult.Rejected;
            else
            {
                input.Position = 0;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(10));
                outcome = await scanner.ScanAsync(input, timeout.Token).WaitAsync(timeout.Token);
            }
        }
        if (outcome == LabDocumentScanResult.Unavailable)
        { logger.LogWarning("Lab document remains quarantined for resource {ResourceId}.", documentId); return; }
        // Scanner I/O deliberately occurs before locks. Re-resolve immutable input and
        // tombstones inside the commit boundary so a delayed result cannot resurrect data.
        database.ChangeTracker.Clear();
        var reportCandidate = await database.LabReports.AsNoTracking().SingleAsync(x => x.Id == candidate.LabReportId, token);
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE id = {candidate.UploadedByUserId} FOR UPDATE").AsNoTracking().SingleAsync(token);
        await database.ClientProfiles.FromSqlInterpolated($"SELECT * FROM client_profiles WHERE id = {reportCandidate.ClientId} FOR UPDATE").AsNoTracking().SingleAsync(token);
        var report = await database.LabReports.FromSqlInterpolated($"SELECT * FROM lab_reports WHERE id = {candidate.LabReportId} FOR UPDATE").AsNoTracking().SingleAsync(token);
        var current = await database.LabReportDocuments.SingleAsync(x => x.Id == documentId, token);
        if (report.DeletedAt != null || current.DeletedAt != null || current.Status != "quarantined" ||
            current.Sha256 != candidate.Sha256 || current.StorageKey != candidate.StorageKey) return;
        current.Status = outcome == LabDocumentScanResult.Clean ? "clean" : "rejected";
        // No grant, version or OCR job is created by a completed scan.
        await database.SaveChangesAsync(token); await transaction.CommitAsync(token);
    }

    public async Task PurgeAsync(Guid documentId, CancellationToken token)
    {
        database.ChangeTracker.Clear();
        var candidate = await database.LabReportDocuments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == documentId && x.Status == "pending_deletion", token);
        if (candidate is null) return;
        var client = await database.LabReports.Where(x => x.Id == candidate.LabReportId).Select(x => x.ClientId).SingleAsync(token);
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await database.ClientProfiles.FromSqlInterpolated($"SELECT * FROM client_profiles WHERE id = {client} FOR UPDATE").AsNoTracking().SingleAsync(token);
        var report = await database.LabReports.FromSqlInterpolated($"SELECT * FROM lab_reports WHERE id = {candidate.LabReportId} FOR UPDATE").SingleAsync(token);
        var doc = await database.LabReportDocuments.SingleAsync(x => x.Id == documentId, token);
        if (report.DeletedAt == null || doc.Status != "pending_deletion" || doc.DeletedAt == null) return;
        // Idempotent physical deletion. On failure the transaction rolls back and the durable
        // pending row is picked up again on the next pass, including after a restart.
        await storage.DeleteAsync(doc.StorageKey, token);
        await PurgeHealthAsync(report.Id, token);
        report.LabName = null; report.CollectedAt = null; report.CollectedDate = null;
        doc.OriginalFileName = ""; doc.Sha256 = ""; doc.Status = "deleted"; doc.PurgedAt = RecordTime.Normalize(clock.GetUtcNow());
        await database.SaveChangesAsync(token); await transaction.CommitAsync(token);
    }

    private async Task PurgeHealthAsync(Guid reportId, CancellationToken token)
    {
        var versions = database.LabReportVersions.Where(x => x.LabReportId == reportId).Select(x => x.Id);
        await database.LabInsights.Where(x => versions.Contains(x.LabReportVersionId)).ExecuteDeleteAsync(token);
        await database.LabReportVerifications.Where(x => versions.Contains(x.LabReportVersionId)).ExecuteDeleteAsync(token);
        await database.LabProcessingJobs.Where(x => x.LabReportId == reportId).ExecuteDeleteAsync(token);
        await database.LabResults.Where(x => x.LabReportId == reportId).ExecuteDeleteAsync(token);
        await database.LabReportVersions.Where(x => x.LabReportId == reportId).ExecuteDeleteAsync(token);
    }

    private async Task PurgeManualAsync(Guid id, CancellationToken token)
    {
        database.ChangeTracker.Clear();
        var client = await database.LabReports.Where(x => x.Id == id).Select(x => x.ClientId).SingleAsync(token);
        await using var tx = await database.Database.BeginTransactionAsync(token);
        await database.ClientProfiles.FromSqlInterpolated($"SELECT * FROM client_profiles WHERE id = {client} FOR UPDATE").AsNoTracking().SingleAsync(token);
        var report = await database.LabReports.FromSqlInterpolated($"SELECT * FROM lab_reports WHERE id = {id} FOR UPDATE").SingleAsync(token);
        if (report.DeletedAt == null || await database.LabReportDocuments.AnyAsync(x => x.LabReportId == id, token)) return;
        await PurgeHealthAsync(id, token);
        report.LabName = null; report.CollectedAt = null; report.CollectedDate = null;
        await database.SaveChangesAsync(token); await tx.CommitAsync(token);
    }
}

// Lets an upload start a maintenance pass at once instead of waiting for the next tick,
// so a clean document reaches the dietitian within seconds. Extra wakes coalesce.
public sealed class LabDocumentScanSignal
{
    private readonly SemaphoreSlim _wake = new(0, 1);
    public void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }
    internal Task<bool> WaitAsync(TimeSpan timeout, CancellationToken token) => _wake.WaitAsync(timeout, token);
}

internal sealed class LabDocumentMaintenanceWorker(IServiceScopeFactory scopes, ILabDocumentStorage storage,
    LabDocumentScanSignal signal, ILogger<LabDocumentMaintenanceWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Keep draining durable tombstones even when issuance or intake is paused.
        if (!storage.IsConfigured) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            await signal.WaitAsync(TimeSpan.FromMinutes(5), stoppingToken);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<LabDocumentMaintenance>().RunAsync(stoppingToken);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested) { logger.LogError("Lab document maintenance requires retry."); }
        }
    }
}
