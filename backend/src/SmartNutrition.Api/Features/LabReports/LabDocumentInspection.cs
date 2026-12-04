using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using SkiaSharp;
using UglyToad.PdfPig;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

public sealed record LabDocumentInspection(int Status, string? MediaType = null, int? PageCount = null, string? Code = null);

// Parser invocation accepts bytes over stdin, never a caller-supplied path/URL.
// It does not load application configuration, connect to a DB, extract OCR or log input.
internal static class LabDocumentInspector
{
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
            return new(200, png ? "image/png" : "image/jpeg");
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
            Console.Write(JsonSerializer.Serialize(Inspect(bytes))); return 0;
        }
        catch { Console.Write(JsonSerializer.Serialize(new LabDocumentInspection(500))); return 1; }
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
            var stdout = LabHttp.Bytes(process.StandardOutput.BaseStream, 4096, timeout.Token);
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
            if (result.Status != 200) throw new ResourceOperationException(result.Status, result.Code == LabImageQuality.Code ? result.Code : null);
            return result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new ResourceOperationException(422); }
        catch (ResourceOperationException) { throw; }
        catch { throw new ResourceOperationException(500); }
        finally { if (started && !process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); } }
    }
}
