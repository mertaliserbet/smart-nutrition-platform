using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using SmartNutrition.Api.Features.Relationships;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace SmartNutrition.Api.Features.LabReports;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class LabDisableFormBindingAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        for (var i = context.ValueProviderFactories.Count - 1; i >= 0; i--)
            if (context.ValueProviderFactories[i] is FormValueProviderFactory or FormFileValueProviderFactory or JQueryFormValueProviderFactory)
                context.ValueProviderFactories.RemoveAt(i);
    }
    public void OnResourceExecuted(ResourceExecutedContext context) { }
}

internal sealed record LabDocumentUpload(byte[] Bytes, string FileName, string? LabName, DateTimeOffset? CollectedAt, DateOnly? CollectedDate);

public sealed class LabUploadCapacity(IOptions<LabReportOptions>? options = null) : IDisposable
{
    private readonly SemaphoreSlim _slots = new(2);
    private readonly PartitionedRateLimiter<Guid> _perUser = PartitionedRateLimiter.Create<Guid, Guid>(user =>
        RateLimitPartition.GetFixedWindowLimiter(user, _ => new FixedWindowRateLimiterOptions
        { PermitLimit = Math.Max(1, options?.Value.UploadsPerMinute ?? 5), Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    internal int PerDay => Math.Max(1, options?.Value.UploadsPerDay ?? 20);
    // Per-account burst bound; the daily bound is counted from stored reports by the caller.
    internal void AcquireUser(Guid userId)
    { using var lease = _perUser.AttemptAcquire(userId); if (!lease.IsAcquired) throw new ResourceOperationException(429); }
    public void Dispose() => _perUser.Dispose();
    internal async Task<IDisposable> Acquire(CancellationToken token)
    {
        // Bound memory before reading an envelope, including requests waiting for a parser.
        if (!await _slots.WaitAsync(0, token)) throw new ResourceOperationException(429);
        return new Lease(_slots);
    }
    private sealed class Lease(SemaphoreSlim slots) : IDisposable
    {
        private int _released;
        public void Dispose() { if (Interlocked.Exchange(ref _released, 1) == 0) slots.Release(); }
    }
}

internal static class LabDocumentMultipart
{
    internal static async Task<LabDocumentUpload> ReadAsync(HttpRequest request, CancellationToken token)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) || !type.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            throw new ResourceOperationException(415);
        var boundary = HeaderUtilities.RemoveQuotes(type.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 128) throw new ResourceOperationException(400);
        // The explicit bounded read also covers chunked requests and TestServer, which do
        // not enforce Kestrel's size feature. No automatic form/temp-file buffering occurs.
        var envelope = await LabHttp.Bytes(request.Body, LabHttp.MaxEnvelope, token);
        using var body = new MemoryStream(envelope, false);
        var reader = new MultipartReader(boundary, body) { HeadersCountLimit = 8, HeadersLengthLimit = 16384 };
        var fields = new Dictionary<string, string>(StringComparer.Ordinal); byte[]? document = null; string? name = null;
        var metadataBytes = 0;
        try
        {
            MultipartSection? part;
            while ((part = await reader.ReadNextSectionAsync(token)) != null)
            {
                if (!ContentDispositionHeaderValue.TryParse(part.ContentDisposition, out var disposition) || disposition.DispositionType != "form-data")
                    throw new ResourceOperationException(400);
                var field = HeaderUtilities.RemoveQuotes(disposition.Name).Value;
                var isFile = disposition.FileName.HasValue || disposition.FileNameStar.HasValue;
                if (isFile)
                {
                    if (field != "document" || document is not null) throw new ResourceOperationException(400);
                    name = HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value;
                    // Names are display metadata only. Reject cross-platform path syntax instead
                    // of using Path.GetFileName (whose slash rules differ by host OS).
                    if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || name.Contains('\\') || name.Contains(':') || name is "." or ".." || name.Any(char.IsControl))
                        throw new ResourceOperationException(422);
                    document = await LabHttp.Bytes(part.Body, LabHttp.MaxFile, token);
                    if (document.Length == 0) throw new ResourceOperationException(422);
                }
                else
                {
                    if (field is not ("labName" or "collectedAt" or "collectedDate") || fields.ContainsKey(field)) throw new ResourceOperationException(400);
                    var bytes = await LabHttp.Bytes(part.Body, 32768, token); metadataBytes += bytes.Length;
                    if (metadataBytes > 32768) throw new ResourceOperationException(413);
                    fields.Add(field, new UTF8Encoding(false, true).GetString(bytes));
                }
            }
        }
        catch (InvalidDataException) { throw new ResourceOperationException(400); }
        catch (IOException) { throw new ResourceOperationException(400); }
        catch (DecoderFallbackException) { throw new ResourceOperationException(400); }
        if (document is null || name is null) throw new ResourceOperationException(400);
        var metadata = LabHttp.Metadata(fields);
        return new(document, name, metadata.Name, metadata.At, metadata.Date);
    }
}
