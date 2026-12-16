using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Features.Relationships;
using SmartNutrition.Api.Infrastructure;

namespace SmartNutrition.Api.Features.LabReports;

[ApiController, Route("api/v1/lab-reports")]
[Authorize(AuthenticationSchemes = WebSessionAuthentication.AccountScheme, Roles = "client,dietitian")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LabReportsController(AppDbContext database, LabReportAccess access, LabReportAvailability availability,
    ILabDocumentStorage storage, LabDocumentInspectionService inspector, LabUploadCapacity capacity, TimeProvider clock,
    LabSyntheticDocumentPolicy synthetic, LabDocumentScanSignal scans) : ControllerBase
{
    [HttpPost, Consumes("multipart/form-data"), RequestSizeLimit(LabHttp.MaxEnvelope), LabDisableFormBinding, ProducesResponseType<LabReportSummaryResponse>(201)]
    public async Task<IActionResult> Upload(CancellationToken token)
    {
        LabHttp.Query(Request); var actor = await access.Actor(HttpContext, token, ownerOnly: true);
        await availability.RequireWriteAsync(token);
        capacity.AcquireUser(actor.UserId);
        await RequireDailyUploadQuota(actor, token);
        using var uploadSlot = await capacity.Acquire(token);
        var upload = await LabDocumentMultipart.ReadAsync(Request, token);
        var inspection = await inspector.InspectAsync(upload.Bytes, token);
        var stored = inspection.Content is { } content && !synthetic.IsFixture(upload.Bytes, inspection.MediaType) ? content : upload.Bytes;
        var key = await storage.StoreAsync(stored, token);
        // Storage precedes DB commit; a failure leaves an orphan eligible for the bounded
        // private-storage sweep, never a visible report or an untracked public object.
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await access.LockOwner(actor, token);
        await RequireDailyUploadQuota(actor, token); // Authoritative under the owner lock.
        var now = RecordTime.Normalize(clock.GetUtcNow());
        var report = new LabReport { ClientId = actor.ClientId!.Value, CreatedByUserId = actor.UserId,
            LabName = upload.LabName, CollectedAt = upload.CollectedAt, CollectedDate = upload.CollectedDate, CreatedAt = now, UpdatedAt = now };
        report.Document = new LabReportDocument { LabReportId = report.Id, UploadedByUserId = actor.UserId,
            OriginalFileName = upload.FileName, MediaType = inspection.MediaType!, SizeBytes = stored.LongLength,
            Sha256 = Convert.ToHexString(SHA256.HashData(stored)).ToLowerInvariant(), StorageKey = key, PageCount = inspection.PageCount, CreatedAt = now };
        database.LabReports.Add(report);
        database.LabReportVersions.Add(new LabReportVersion { LabReportId = report.Id, VersionNumber = 1, RecordedByUserId = actor.UserId,
            CreatedAt = now, SnapshotJson = JsonSerializer.Serialize(new { report.LabName, report.CollectedAt, report.CollectedDate, results = Array.Empty<object>() }, LabHttp.Json) });
        await database.SaveChangesAsync(token); await transaction.CommitAsync(token);
        scans.Wake(); // Scan now rather than at the next maintenance tick.
        return Created($"/api/v1/lab-reports/{report.Id}", LabReportSummaryResponse.From(report));
    }

    // Deleted uploads still count, so upload/delete cycles cannot exceed the bound.
    private async Task RequireDailyUploadQuota(ProfileIdentity actor, CancellationToken token)
    {
        var since = clock.GetUtcNow().AddDays(-1);
        if (await database.LabReports.CountAsync(x => x.ClientId == actor.ClientId && x.Source == "document" && x.CreatedAt >= since, token) >= capacity.PerDay)
            throw new ResourceOperationException(429, "lab_upload_daily_limit");
    }

    [HttpGet, ProducesResponseType<PagedResponse<LabReportSummaryResponse>>(200)]
    public async Task<IActionResult> List(CancellationToken token)
    {
        LabHttp.Query(Request, "page", "pageSize"); LabHttp.NoBody(Request); var page = LabHttp.Page(Request);
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var actor = await access.Actor(HttpContext, token, ownerOnly: true);
        var query = database.LabReports.AsNoTracking().Include(x => x.Document).Where(x => x.ClientId == actor.ClientId && x.DeletedAt == null);
        var count = await query.CountAsync(token);
        var rows = await query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip((page.Page - 1) * page.Size).Take(page.Size).ToListAsync(token);
        return Ok(new PagedResponse<LabReportSummaryResponse>(await LabReportMetadata.Read(database, rows, token), count));
    }

    [HttpGet("{id:guid}"), ProducesResponseType<LabReportSummaryResponse>(200)]
    public async Task<IActionResult> Get(Guid id, CancellationToken token)
    {
        LabHttp.Query(Request); LabHttp.NoBody(Request);
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var report = await access.Report(await access.Actor(HttpContext, token), id, token);
        return Ok((await LabReportMetadata.Read(database, new[] { report }, token))[0]);
    }

    [HttpGet("{id:guid}/document")]
    public async Task<IActionResult> Document(Guid id, CancellationToken token)
    {
        LabHttp.Query(Request); LabHttp.NoBody(Request);
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var report = await access.Report(await access.Actor(HttpContext, token), id, token);
        var doc = report.Document ?? throw new ResourceOperationException(404);
        if (doc.Status != "clean" || doc.DeletedAt is not null) throw new ResourceOperationException(409);
        var range = LabDocumentRange.Parse(Request.Headers.ContainsKey("Range") ? Request.Headers.Range.ToString() : null, doc.SizeBytes);
        Response.Headers.AcceptRanges = "bytes";
        if (range is null)
        {
            Response.Headers.ContentRange = $"bytes */{doc.SizeBytes}";
            return StatusCode(416, ApiErrors.Create(HttpContext, 416));
        }
        var stream = await storage.OpenAsync(doc.StorageKey, token);
        if (!stream.CanSeek || stream.Length != doc.SizeBytes) { await stream.DisposeAsync(); throw new ResourceOperationException(500); }
        // This is the original download. No browser execution of active PDF content is enabled.
        Response.Headers.ContentDisposition = "attachment";
        return new LabDocumentStreamResult(stream, doc.MediaType, doc.SizeBytes, range.Value);
    }

    [HttpGet("{id:guid}/sharing"), ProducesResponseType<LabReportShareResponse>(200)]
    public async Task<IActionResult> Sharing(Guid id, CancellationToken token)
    {
        LabHttp.Query(Request, "relationshipId"); LabHttp.NoBody(Request); var relationship = LabHttp.Relationship(Request);
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var actor = await access.Actor(HttpContext, token, ownerOnly: true);
        await access.Report(actor, id, token, ownerOnly: true); await access.OwnRelationship(actor, relationship, token);
        return Ok(LabReportShareResponse.From(await database.LabReportShares.AsNoTracking().SingleOrDefaultAsync(x => x.LabReportId == id && x.RelationshipId == relationship, token), id, relationship));
    }

    [HttpPatch("{id:guid}/sharing"), Consumes("application/json"), RequestSizeLimit(4096), ProducesResponseType<LabReportShareResponse>(200)]
    public async Task<IActionResult> Share(Guid id, CancellationToken token)
    {
        LabHttp.Query(Request); var actor = await access.Actor(HttpContext, token, ownerOnly: true);
        var request = await LabHttp.Body<UpdateLabReportShareRequest>(Request, token);
        if (request.RelationshipId == Guid.Empty) throw new ResourceOperationException(422);
        if (request.IsGranted) await availability.RequireWriteAsync(token, sharing: true);
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        // isGranted=false hides this report from the relationship; true removes the hide. Unhiding
        // grants nothing by itself: expert access still needs the relationship-wide consent,
        // category permission and a clean document on every request.
        await access.LockReport(actor, id, token); await access.OwnRelationship(actor, request.RelationshipId, token, active: request.IsGranted);
        var row = await database.LabReportShares.SingleOrDefaultAsync(x => x.LabReportId == id && x.RelationshipId == request.RelationshipId, token);
        var now = RecordTime.Normalize(clock.GetUtcNow());
        if (row is null && !request.IsGranted)
        {
            row = new LabReportShare { LabReportId = id, RelationshipId = request.RelationshipId, IsGranted = false, CreatedAt = now, UpdatedAt = now };
            database.LabReportShares.Add(row);
        }
        else if (row is not null) { row.IsGranted = request.IsGranted; row.UpdatedAt = now; }
        if (!request.IsGranted)
            await LabAnalysisService.CancelAsync(database.LabProcessingJobs.Where(x => x.LabReportId == id && x.RelationshipId == request.RelationshipId), now, token);
        await database.SaveChangesAsync(token); await transaction.CommitAsync(token);
        return Ok(LabReportShareResponse.From(row, id, request.RelationshipId));
    }

    [HttpDelete("{id:guid}"), ProducesResponseType(204)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken token)
    {
        LabHttp.Query(Request); LabHttp.NoBody(Request); var actor = await access.Actor(HttpContext, token, ownerOnly: true);
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var report = await access.LockReport(actor, id, token); var now = RecordTime.Normalize(clock.GetUtcNow()); report.DeletedAt = now;
        var doc = await database.LabReportDocuments.SingleOrDefaultAsync(x => x.LabReportId == id, token);
        if (doc is not null) { doc.DeletedAt = now; doc.Status = "pending_deletion"; }
        await LabAnalysisService.CancelAsync(database.LabProcessingJobs.Where(x => x.LabReportId == id), now, token);
        await database.LabReportShares.Where(x => x.LabReportId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsGranted, false).SetProperty(x => x.UpdatedAt, now), token);
        await database.SaveChangesAsync(token); await transaction.CommitAsync(token); return NoContent();
    }
}

internal readonly record struct LabDocumentRange(long Start, long End, bool Partial)
{
    internal static LabDocumentRange? Parse(string? input, long length)
    {
        if (input is null) return new(0, length - 1, false);
        if (!input.StartsWith("bytes=", StringComparison.Ordinal) || input.Contains(',')) return null;
        var parts = input[6..].Split('-');
        if (parts.Length != 2 || parts.All(string.IsNullOrEmpty)) return null;
        bool Number(string s, out long value) => long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        if (parts[0].Length == 0)
            return Number(parts[1], out var suffix) && suffix > 0 ? new(Math.Max(0, length - suffix), length - 1, true) : null;
        if (!Number(parts[0], out var start) || start >= length) return null;
        var end = length - 1;
        if (parts[1].Length > 0 && (!Number(parts[1], out end) || end < start)) return null;
        return new(start, Math.Min(end, length - 1), true);
    }
}

internal sealed class LabDocumentStreamResult(Stream stream, string mediaType, long length, LabDocumentRange range) : IActionResult
{
    public async Task ExecuteResultAsync(ActionContext context)
    {
        await using (stream)
        {
            var response = context.HttpContext.Response; var token = context.HttpContext.RequestAborted;
            response.StatusCode = range.Partial ? 206 : 200; response.ContentType = mediaType;
            response.ContentLength = range.End - range.Start + 1;
            if (range.Partial) response.Headers.ContentRange = $"bytes {range.Start}-{range.End}/{length}";
            stream.Position = range.Start; var remaining = response.ContentLength.Value; var buffer = new byte[65536];
            while (remaining > 0)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), token);
                if (read == 0) throw new IOException("Document stream ended unexpectedly.");
                await response.Body.WriteAsync(buffer.AsMemory(0, read), token); remaining -= read;
            }
        }
    }
}

[ApiController, Route("api/v1/dietitian/clients/{clientId:guid}/lab-reports")]
[Authorize(AuthenticationSchemes = WebSessionAuthentication.AccountScheme, Roles = "client,dietitian")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DietitianLabReportsController(AppDbContext database, LabReportAccess access) : ControllerBase
{
    [HttpGet, ProducesResponseType<PagedResponse<LabReportSummaryResponse>>(200)]
    public async Task<IActionResult> List(Guid clientId, CancellationToken token)
    {
        LabHttp.Query(Request, "page", "pageSize"); LabHttp.NoBody(Request); var page = LabHttp.Page(Request);
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var actor = await access.Actor(HttpContext, token); var relationship = await access.ExpertRelationship(actor, clientId, token);
        var query = database.LabReports.AsNoTracking().Include(x => x.Document).Where(x => x.ClientId == clientId && x.DeletedAt == null &&
            !database.LabReportShares.Any(s => s.LabReportId == x.Id && s.RelationshipId == relationship && !s.IsGranted) &&
            (x.Document == null || x.Document.Status == "clean"));
        var count = await query.CountAsync(token);
        var rows = await query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip((page.Page - 1) * page.Size).Take(page.Size).ToListAsync(token);
        return Ok(new PagedResponse<LabReportSummaryResponse>(await LabReportMetadata.Read(database, rows, token), count));
    }

    [HttpGet("result-history"), ProducesResponseType<LabResultHistoryResponse>(200)]
    public async Task<IActionResult> ResultHistory(Guid clientId, CancellationToken token)
    {
        LabHttp.Query(Request, "testCode", "unit", "page", "pageSize", "consistencyToken"); LabHttp.NoBody(Request); var page = LabHttp.Page(Request);
        string? unit = Request.Query["unit"], expected = Request.Query.ContainsKey("consistencyToken") ? Request.Query["consistencyToken"].ToString() : null;
        var analyte = LabResultHistory.Analyte(Request.Query["testCode"], unit);
        if (expected is { Length: 0 or > 64 }) throw new ResourceOperationException(400);
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var actor = await access.Actor(HttpContext, token); var relationship = await access.ExpertRelationship(actor, clientId, token);
        return Ok(await LabResultHistory.Read(database, clientId, relationship, analyte, unit!, page, expected, token));
    }
}
