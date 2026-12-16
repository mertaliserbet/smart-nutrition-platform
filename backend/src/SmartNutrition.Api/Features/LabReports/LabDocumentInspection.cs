using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

// Content is the re-encoded image (pixels only) that replaces the upload; null for PDFs, which are stored as received.
public sealed record LabDocumentInspection(int Status, string? MediaType = null, int? PageCount = null, string? Code = null, byte[]? Content = null);

// Parser invocation accepts bytes over stdin, never a caller-supplied path/URL.
// It does not load application configuration, connect to a DB, extract OCR or log input.
internal static class LabDocumentInspector
{
    // The output is read only by the parent process, never rendered. Relaxed escaping keeps
    // base64 '+' unescaped, so the size bound below stays exact for the re-encoded image.
    internal static readonly JsonSerializerOptions Output = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    internal static int MaxOutputBytes => (LabHttp.MaxFile + 2) / 3 * 4 + 4096;
    internal static LabDocumentInspection Inspect(byte[] bytes)
    {
        if (bytes.Length is 0 or > LabHttp.MaxFile) return new(bytes.Length == 0 ? 422 : 413);
        try
        {
            if (bytes.AsSpan().StartsWith("%PDF-"u8))
            {
                using var pdf = PdfDocument.Open(bytes, new ParsingOptions { UseLenientParsing = false });
                if (pdf.IsEncrypted || pdf.NumberOfPages is < 1 or > 20) return new(422);
                // Resolve each page's actual structure/content, rather than trusting /Count.
                foreach (var page in pdf.GetPages()) { _ = page.Width; _ = page.Height; }
                if (LabPdfActiveContent.Found(pdf)) return new(422, Code: LabPdfActiveContent.Code);
                return new(200, "application/pdf", pdf.NumberOfPages);
            }
            var png = bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            var jpeg = bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 });
            if (!png && !jpeg) return new(415);
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0) return new(422);
            if ((long)codec.Info.Width * codec.Info.Height > 40_000_000) return new(422);
            if (codec.EncodedFormat != (png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg)) return new(415);
            using var bitmap = new SKBitmap(new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888));
            if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success) return new(422);
            if (!LabImageQuality.Acceptable(bitmap)) return new(422, Code: LabImageQuality.Code);
            // Re-encode from decoded pixels: metadata (EXIF location etc.), trailing data and any
            // other file type hidden in the upload are dropped. EXIF orientation is applied first.
            using var oriented = LabImageSanitizer.Orient(bitmap, codec.EncodedOrigin);
            using var encoded = oriented.Encode(png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, png ? 100 : 92);
            if (encoded is null) return new(422);
            var content = encoded.ToArray();
            if (content.Length > LabHttp.MaxFile) return new(413);
            return new(200, png ? "image/png" : "image/jpeg", Content: content);
        }
        catch (DllNotFoundException) { return new(500); }
        catch (TypeInitializationException) { return new(500); }
        catch { return new(422); } // Parser diagnostics may contain document text; never propagate them.
    }
    internal static async Task<int> RunAsync()
    {
        try
        {
            var bytes = await LabHttp.Bytes(Console.OpenStandardInput(), LabHttp.MaxFile, default);
            Console.Write(JsonSerializer.Serialize(Inspect(bytes), Output)); return 0;
        }
        catch { Console.Write(JsonSerializer.Serialize(new LabDocumentInspection(500))); return 1; }
    }
}

// PDFs may carry scripts, launch actions, embedded files or forms that run in a reader.
// A lab report needs none of these, so any document that declares one is rejected.
// Every indirect object is resolved, including objects held in object streams; names are
// compared after PdfPig decodes #xx escapes, so /J#61vaScript is caught as /JavaScript.
internal static class LabPdfActiveContent
{
    internal const string Code = "lab_document_active_content";
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    { "JavaScript", "JS", "Launch", "EmbeddedFile", "EmbeddedFiles", "XFA", "RichMedia", "ImportData", "SubmitForm", "GoToE", "GoToR", "Sound", "Movie" };

    internal static bool Found(PdfDocument pdf)
    {
        foreach (var reference in pdf.Structure.CrossReferenceTable.ObjectOffsets.Keys)
            if (Active(pdf.Structure.GetObject(reference).Data, 0)) return true;
        return false;
    }

    private static bool Active(IToken token, int depth) => depth > 64 || token switch
    {
        NameToken name => Names.Contains(name.Data),
        DictionaryToken dictionary => dictionary.Data.Any(x => Names.Contains(x.Key) || Active(x.Value, depth + 1)),
        ArrayToken array => array.Data.Any(x => Active(x, depth + 1)),
        StreamToken stream => Active(stream.StreamDictionary, depth + 1),
        _ => false,
    };
}

internal static class LabImageSanitizer
{
    // Returns a new bitmap with the EXIF origin applied (the caller disposes both).
    internal static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        float w = source.Width, h = source.Height;
        var matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var result = new SKBitmap(new SKImageInfo(swap ? source.Height : source.Width, swap ? source.Width : source.Height, source.ColorType, source.AlphaType));
        using var canvas = new SKCanvas(result);
        canvas.SetMatrix(matrix);
        canvas.DrawBitmap(source, 0, 0);
        return result;
    }
}

// Rejects photos too small or blurred to read digits reliably, before any extraction.
// Thresholds were calibrated on the layout fixtures and blurred copies of them: sharp text
// scores 150-390 and a 1.5 px Gaussian blur about 25, so 15 rejects only clearly blurred images.
internal static class LabImageQuality
{
    internal const string Code = "lab_image_quality_too_low";
    internal const long MinimumPixels = 300_000;
    internal const int MinimumSharpness = 15;
    private const int WorkingLongSide = 1600;

    internal static bool Acceptable(SKBitmap bitmap) =>
        (long)bitmap.Width * bitmap.Height >= MinimumPixels && Sharpness(bitmap) >= MinimumSharpness;

    // 99.5th percentile of the absolute 4-neighbour Laplacian on a size-normalised
    // grayscale copy. A percentile, not a variance, so white margins do not count as blur.
    internal static int Sharpness(SKBitmap bitmap)
    {
        var scale = Math.Min(1.0, (double)WorkingLongSide / Math.Max(bitmap.Width, bitmap.Height));
        var info = new SKImageInfo(Math.Max(3, (int)Math.Round(bitmap.Width * scale)), Math.Max(3, (int)Math.Round(bitmap.Height * scale)), SKColorType.Rgba8888, SKAlphaType.Premul);
        using var resized = scale < 1.0 || bitmap.ColorType != SKColorType.Rgba8888 ? bitmap.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)) : null;
        var small = resized ?? bitmap;
        if (small.ColorType != SKColorType.Rgba8888) return 0;
        int width = small.Width, height = small.Height;
        var pixels = small.GetPixelSpan(); var gray = new int[width * height];
        for (var i = 0; i < gray.Length; i++) gray[i] = (299 * pixels[4 * i] + 587 * pixels[4 * i + 1] + 114 * pixels[4 * i + 2]) / 1000;
        var histogram = new long[4 * 255 + 1]; long count = 0;
        for (var y = 1; y < height - 1; y++)
            for (var x = 1; x < width - 1; x++)
            {
                var i = y * width + x;
                histogram[Math.Abs(4 * gray[i] - gray[i - 1] - gray[i + 1] - gray[i - width] - gray[i + width])]++; count++;
            }
        var target = (long)(count * 0.995); long seen = 0;
        for (var value = 0; value < histogram.Length; value++) if ((seen += histogram[value]) > target) return value;
        return 0;
    }
}

public sealed class LabDocumentInspectionService
{
    private readonly SemaphoreSlim _capacity = new(2);
    public async Task<LabDocumentInspection> InspectAsync(byte[] bytes, CancellationToken token)
    {
        await _capacity.WaitAsync(token);
        try { return await Run(bytes, token); }
        finally { _capacity.Release(); }
    }
    private static async Task<LabDocumentInspection> Run(byte[] bytes, CancellationToken token)
    {
        var dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        var info = new ProcessStartInfo(dotnet) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(typeof(Program).Assembly.Location); info.ArgumentList.Add("--inspect-lab-document");
        // Child never receives the API's connection strings, signing keys or SMTP credentials.
        foreach (var name in info.Environment.Keys.ToArray())
            if (name is not ("SystemRoot" or "SYSTEMROOT" or "WINDIR" or "PATH" or "Path" or "DOTNET_ROOT")) info.Environment.Remove(name);
        info.Environment["DOTNET_GCHeapHardLimit"] = "10000000"; // 256 MiB managed heap, plus bounded native decoding.
        using var process = new Process { StartInfo = info };
        var started = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            if (!process.Start()) throw new ResourceOperationException(500);
            started = true;
            // Room for a base64 re-encoded image of at most MaxFile bytes plus the JSON envelope.
            var stdout = LabHttp.Bytes(process.StandardOutput.BaseStream, LabDocumentInspector.MaxOutputBytes, timeout.Token);
            var stderr = LabHttp.Bytes(process.StandardError.BaseStream, 4096, timeout.Token);
            await process.StandardInput.BaseStream.WriteAsync(bytes, timeout.Token); process.StandardInput.Close();
            while (!process.HasExited)
            {
                if (process.WorkingSet64 > 512L * 1024 * 1024) throw new ResourceOperationException(422);
                await Task.Delay(50, timeout.Token);
            }
            await process.WaitForExitAsync(timeout.Token);
            await stderr; // Deliberately discarded, never logged.
            var output = await stdout;
            if (process.ExitCode != 0) throw new ResourceOperationException(500);
            var result = JsonSerializer.Deserialize<LabDocumentInspection>(output) ?? throw new ResourceOperationException(500);
            if (result.Status != 200) throw new ResourceOperationException(result.Status, result.Code is LabImageQuality.Code or LabPdfActiveContent.Code ? result.Code : null);
            if (result.MediaType != "application/pdf" && result.Content is not { Length: > 0 }) throw new ResourceOperationException(500);
            return result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new ResourceOperationException(422); }
        catch (ResourceOperationException) { throw; }
        catch { throw new ResourceOperationException(500); }
        finally { if (started && !process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); } }
    }
}
