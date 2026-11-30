using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Net.Http.Headers;
using SkiaSharp;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.FoodAnalyses;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class FoodAnalysisDisableFormBindingAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        for (var i = context.ValueProviderFactories.Count - 1; i >= 0; i--)
            if (context.ValueProviderFactories[i] is FormValueProviderFactory or FormFileValueProviderFactory or JQueryFormValueProviderFactory)
                context.ValueProviderFactories.RemoveAt(i);
    }
    public void OnResourceExecuted(ResourceExecutedContext context) { }
}

public sealed class FoodAnalysisUploadCapacity
{
    private readonly SemaphoreSlim _slots = new(2);
    private readonly SemaphoreSlim _replaySlots = new(1);
    internal async Task<IDisposable> Acquire(CancellationToken token, bool replay = false)
    {
        // A separately bounded lane keeps existing receipts readable when new uploads
        // fill their slots, without allowing unbounded replay bodies or native decoders.
        var slots = replay ? _replaySlots : _slots;
        if (!await slots.WaitAsync(0, token)) throw new ResourceOperationException(429);
        return new Lease(slots);
    }
    private sealed class Lease(SemaphoreSlim slots) : IDisposable
    {
        private int _released;
        public void Dispose() { if (Interlocked.Exchange(ref _released, 1) == 0) slots.Release(); }
    }
}

internal sealed record NormalizedFoodImage(byte[] Bytes, int Width, int Height);
internal sealed record FoodImageNormalization(int Status, byte[]? Bytes = null, int Width = 0, int Height = 0);

internal static class FoodImageUpload
{
    internal const int MaxFileBytes = 4 * 1024 * 1024;
    internal const int MaxRequestBytes = MaxFileBytes + 16384;

    internal static async Task<(byte[] Bytes, string MediaType)> ReadAsync(HttpRequest request, CancellationToken token)
    {
        if (request.ContentLength > MaxRequestBytes) throw new ResourceOperationException(413);
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var media) || media.MediaType != "multipart/form-data")
            throw new ResourceOperationException(415);
        var boundary = HeaderUtilities.RemoveQuotes(media.Boundary).Value;
        if (string.IsNullOrEmpty(boundary) || boundary.Length > 128) throw new ResourceOperationException(400);
        try
        {
            // No IFormFile/ReadFormAsync: input never spools to ASP.NET's shared temp folder.
            using var counted = new LengthLimitedReadStream(request.Body, MaxRequestBytes);
            var reader = new MultipartReader(boundary, counted) { HeadersCountLimit = 8, HeadersLengthLimit = 8192, BodyLengthLimit = MaxRequestBytes };
            var section = await reader.ReadNextSectionAsync(token) ?? throw new ResourceOperationException(400);
            if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) ||
                disposition.DispositionType != "form-data" || HeaderUtilities.RemoveQuotes(disposition.Name).Value != "image" ||
                !disposition.FileName.HasValue && !disposition.FileNameStar.HasValue)
                throw new ResourceOperationException(400);
            var type = section.ContentType;
            if (type is not ("image/png" or "image/jpeg")) throw new ResourceOperationException(415);
            var bytes = await ReadBoundedAsync(section.Body, MaxFileBytes, token);
            if (bytes.Length == 0) throw new ResourceOperationException(422);
            if (await reader.ReadNextSectionAsync(token) is not null) throw new ResourceOperationException(400);
            if (type == "image/png" && !bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                type == "image/jpeg" && !bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 })) throw new ResourceOperationException(415);
            return (bytes, type);
        }
        catch (InvalidDataException) { throw new ResourceOperationException(400); }
        catch (IOException) { throw new ResourceOperationException(400); }
    }

    internal static async Task<byte[]> ReadBoundedAsync(Stream stream, int maxBytes, CancellationToken token, bool provider = false)
    {
        using var output = new MemoryStream(); var buffer = new byte[8192];
        while (true)
        {
            var count = await stream.ReadAsync(buffer, token); if (count == 0) break;
            if (output.Length + count > maxBytes)
            {
                if (provider) throw new FoodAnalysisFailure("food_analysis_invalid_output");
                throw new ResourceOperationException(413);
            }
            await output.WriteAsync(buffer.AsMemory(0, count), token);
        }
        return output.ToArray();
    }

    private sealed class LengthLimitedReadStream(Stream inner, long limit) : Stream
    {
        private long _read;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            var count = await inner.ReadAsync(buffer, token); _read += count;
            if (_read > limit) throw new ResourceOperationException(413);
            return count;
        }
        public override int Read(byte[] buffer, int offset, int count)
        { var read = inner.Read(buffer, offset, count); _read += read; if (_read > limit) throw new ResourceOperationException(413); return read; }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

// Untrusted native decoding runs in a bounded child without API/DB credentials or disk files.
public sealed class FoodImageNormalizer
{
    private readonly SemaphoreSlim _capacity = new(2);
    private readonly SemaphoreSlim _replayCapacity = new(1);
    internal async Task<NormalizedFoodImage> NormalizeAsync(byte[] bytes, CancellationToken token, bool replay = false)
    {
        var slots = replay ? _replayCapacity : _capacity;
        if (!await slots.WaitAsync(0, token)) throw new ResourceOperationException(429);
        try
        {
            var dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
            var info = new ProcessStartInfo(dotnet) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            info.ArgumentList.Add(typeof(Program).Assembly.Location); info.ArgumentList.Add("--normalize-food-image");
            foreach (var name in info.Environment.Keys.ToArray())
                if (name is not ("SystemRoot" or "SYSTEMROOT" or "WINDIR" or "PATH" or "Path" or "DOTNET_ROOT")) info.Environment.Remove(name);
            info.Environment["DOTNET_GCHeapHardLimit"] = "10000000";
            using var process = new Process { StartInfo = info };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var started = false;
            try
            {
                if (!process.Start()) throw new ResourceOperationException(503); started = true;
                var output = FoodImageUpload.ReadBoundedAsync(process.StandardOutput.BaseStream, 6 * 1024 * 1024, timeout.Token);
                var errors = FoodImageUpload.ReadBoundedAsync(process.StandardError.BaseStream, 8192, timeout.Token);
                await process.StandardInput.BaseStream.WriteAsync(bytes, timeout.Token); process.StandardInput.Close();
                while (!process.HasExited)
                {
                    if (process.WorkingSet64 > 512L * 1024 * 1024) throw new ResourceOperationException(422);
                    await Task.Delay(25, timeout.Token);
                }
                await process.WaitForExitAsync(timeout.Token); await errors; // Discard diagnostics; they may contain input.
                if (process.ExitCode != 0) throw new ResourceOperationException(422);
                var result = JsonSerializer.Deserialize<FoodImageNormalization>(await output) ?? throw new ResourceOperationException(503);
                if (result.Status != 200) throw new ResourceOperationException(result.Status);
                if (result.Bytes is null || result.Bytes.Length > FoodImageUpload.MaxFileBytes || result.Width is < 1 or > 1600 || result.Height is < 1 or > 1600)
                    throw new ResourceOperationException(503);
                return new(result.Bytes, result.Width, result.Height);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new ResourceOperationException(422); }
            catch (JsonException) { throw new ResourceOperationException(503); }
            finally { if (started && !process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); } }
        }
        finally { slots.Release(); }
    }

    internal static FoodImageNormalization Decode(byte[] bytes)
    {
        try
        {
            if (bytes.Length == 0 || bytes.Length > FoodImageUpload.MaxFileBytes) return new(422);
            using var data = SKData.CreateCopy(bytes); using var codec = SKCodec.Create(data);
            if (codec is null)
            {
                var knownSignature = bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) || bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 });
                return new(knownSignature ? 422 : 415);
            }
            if (codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg)) return new(415);
            var width = codec.Info.Width; var height = codec.Info.Height;
            if (width < 1 || height < 1 || (long)width * height > 12_000_000 || codec.FrameCount > 1) return new(422);
            using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
            if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success) return new(422);
            var origin = codec.EncodedOrigin; var swap = (int)origin >= 5;
            var scale = Math.Min(1d, 1600d / Math.Max(width, height));
            var outWidth = Math.Max(1, (int)Math.Round((swap ? height : width) * scale));
            var outHeight = Math.Max(1, (int)Math.Round((swap ? width : height) * scale));
            using var normalized = new SKBitmap(new SKImageInfo(outWidth, outHeight, SKColorType.Rgba8888, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(normalized))
            {
                canvas.Clear(SKColors.White); canvas.Scale((float)scale);
                switch (origin)
                {
                    case SKEncodedOrigin.TopRight: canvas.Translate(width, 0); canvas.Scale(-1, 1); break;
                    case SKEncodedOrigin.BottomRight: canvas.Translate(width, height); canvas.RotateDegrees(180); break;
                    case SKEncodedOrigin.BottomLeft: canvas.Translate(0, height); canvas.Scale(1, -1); break;
                    case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
                    case SKEncodedOrigin.RightTop: canvas.Translate(height, 0); canvas.RotateDegrees(90); break;
                    case SKEncodedOrigin.RightBottom: canvas.Translate(height, width); canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
                    case SKEncodedOrigin.LeftBottom: canvas.Translate(0, width); canvas.RotateDegrees(270); break;
                }
                canvas.DrawBitmap(bitmap, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
            }
            // A fresh raster/encoder carries no EXIF, GPS, comments, profiles or appended payload.
            using var image = SKImage.FromBitmap(normalized); using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 85);
            return encoded is null || encoded.Size > FoodImageUpload.MaxFileBytes ? new(422) : new(200, encoded.ToArray(), outWidth, outHeight);
        }
        catch (DllNotFoundException) { return new(503); }
        catch (TypeInitializationException) { return new(503); }
        catch { return new(422); }
    }

    internal static async Task<int> RunAsync()
    {
        try
        {
            var bytes = await FoodImageUpload.ReadBoundedAsync(Console.OpenStandardInput(), FoodImageUpload.MaxFileBytes, default);
            Console.Write(JsonSerializer.Serialize(Decode(bytes))); return 0;
        }
        catch { Console.Write(JsonSerializer.Serialize(new FoodImageNormalization(422))); return 1; }
    }
}
