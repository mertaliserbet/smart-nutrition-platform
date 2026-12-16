using System.Buffers.Binary;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using SkiaSharp;
using SmartNutrition.Api.Features.LabReports;
using SmartNutrition.Api.Features.Relationships;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Writer;

namespace SmartNutrition.Api.Tests;

public sealed class LabDocumentTests
{
    [Theory]
    [InlineData(null, 0, 9, false)]
    [InlineData("bytes=0-2", 0, 2, true)]
    [InlineData("bytes=8-", 8, 9, true)]
    [InlineData("bytes=-3", 7, 9, true)]
    [InlineData("bytes=0-999", 0, 9, true)]
    [InlineData("bytes=-999", 0, 9, true)]
    public void SingleRangesAreBounded(string? header, long start, long end, bool partial) =>
        Assert.Equal(new LabDocumentRange(start, end, partial), LabDocumentRange.Parse(header, 10));

    [Theory]
    [InlineData("bytes=10-")]
    [InlineData("bytes=4-2")]
    [InlineData("bytes=0-1,4-5")]
    [InlineData("items=0-1")]
    [InlineData("bytes=-0")]
    [InlineData("bytes=+1-2")]
    [InlineData("bytes=-")]
    [InlineData("bytes=99999999999999999999999-")]
    [InlineData("")]
    public void UnsupportedOrInvalidRangesAreRejected(string header) => Assert.Null(LabDocumentRange.Parse(header, 10));

    [Fact]
    public void ActualContentDeterminesMimeAndPageCount()
    {
        Assert.Equal(new LabDocumentInspection(200, "application/pdf", 20), LabDocumentInspector.Inspect(Pdf(20)));
        Assert.Equal(422, LabDocumentInspector.Inspect(Pdf(21)).Status);
        Assert.Equal(422, LabDocumentInspector.Inspect("%PDF-1.7\nnot a document"u8.ToArray()).Status);
        Assert.Equal(415, LabDocumentInspector.Inspect("<html>not a document</html>"u8.ToArray()).Status);
        Assert.Equal(422, LabDocumentInspector.Inspect([]).Status);
        Assert.Equal(413, LabDocumentInspector.Inspect(new byte[LabHttp.MaxFile + 1]).Status);
        Assert.Equal("image/png", LabDocumentInspector.Inspect(Png()).MediaType);
        Assert.Equal("image/jpeg", LabDocumentInspector.Inspect(Page(SKEncodedImageFormat.Jpeg)).MediaType);
    }

    [Fact]
    public void TinyOrBlurredPhotosAreRejectedBeforeExtraction()
    {
        Assert.True(LabImageQuality.Sharpness(SKBitmap.Decode(Png())) > 100);
        foreach (var bytes in new[] { Page(SKEncodedImageFormat.Png, 600, 400), Page(SKEncodedImageFormat.Jpeg, blur: 3),
            Page(SKEncodedImageFormat.Png, blank: true) })
            Assert.Equal(new LabDocumentInspection(422, Code: LabImageQuality.Code), LabDocumentInspector.Inspect(bytes));
        // A slightly soft photo is still accepted; the double read catches what remains.
        Assert.Equal(200, LabDocumentInspector.Inspect(Page(SKEncodedImageFormat.Jpeg, blur: 0.7f)).Status);
    }

    [Fact]
    public void CorruptAndOversizedImagesCannotPassInspection()
    {
        var png = Png();
        Assert.Equal(422, LabDocumentInspector.Inspect(png[..33]).Status);
        // Valid IHDR CRC with excessive dimensions: reject before allocating pixels.
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16, 4), 8000);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20, 4), 6000);
        var crc = 0xffffffffu;
        foreach (var value in png.AsSpan(12, 17)) { crc ^= value; for (var i = 0; i < 8; i++) crc = (crc >> 1) ^ (0xedb88320u & (uint)-(int)(crc & 1)); }
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29, 4), ~crc);
        Assert.Equal(422, LabDocumentInspector.Inspect(png).Status);
    }

    [Fact]
    public void PasswordProtectedPdfIsRejectedWithoutAskingForOrTryingPasswords() =>
        Assert.Equal(422, LabDocumentInspector.Inspect(EncryptedPdf()).Status);

    [Fact]
    public void MetadataPreservesKnownDatePrecisionAndRequiresExplicitOffset()
    {
        var result = LabHttp.Metadata(new Dictionary<string, string> { ["labName"] = " Synthetic ", ["collectedAt"] = "2026-11-29T11:22:33+03:00" });
        Assert.Equal("Synthetic", result.Name); Assert.Equal(8, result.At!.Value.Hour); Assert.Null(result.Date);
        foreach (var instant in new[] { "2026-11-29T11:22:33", "not a date", "2026-02-30T00:00:00Z" })
            Assert.Throws<ResourceOperationException>(() => LabHttp.Metadata(new Dictionary<string, string> { ["collectedAt"] = instant }));
        Assert.Throws<ResourceOperationException>(() => LabHttp.Metadata(new Dictionary<string, string> { ["collectedAt"] = "2026-11-29T00:00:00Z", ["collectedDate"] = "2026-11-29" }));
        Assert.Throws<ResourceOperationException>(() => LabHttp.Metadata(new Dictionary<string, string> { ["labName"] = "test\0value" }));
        Assert.Throws<ResourceOperationException>(() => LabHttp.Metadata(new Dictionary<string, string> { ["labName"] = string.Concat(Enumerable.Repeat("😀", 201)) }));
        Assert.Equal(200, LabHttp.Metadata(new Dictionary<string, string> { ["labName"] = string.Concat(Enumerable.Repeat("😀", 200)) }).Name!.EnumerateRunes().Count());
        Assert.Null(LabHttp.Metadata(new Dictionary<string, string>()).At);
    }

    [Fact]
    public async Task NoApplicationScannerCanProduceSyntheticCleanAndProductionHasNoConsentPolicy()
    {
        Assert.Equal(LabDocumentScanResult.Unavailable, await new UnavailableLabDocumentScanner().ScanAsync(new MemoryStream(Png()), default));
        var options = Options.Create(new LabReportOptions { SyntheticDevelopmentEnabled = true });
        var policy = new LabConsentPolicy(new LabEnvironment("Production"), options);
        Assert.False(policy.Available);
        Assert.Throws<ResourceOperationException>(() => policy.Validate(new CreateConsentRecordRequest { PolicyVersion = LabConsentPolicy.SyntheticVersion }, default));
    }

    [Fact]
    public void SyntheticStorageDefaultsToPerUserFolderOutsideRepositoryWhenPathIsEmpty()
    {
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SmartNutrition", "lab-synthetic-documents");
        Assert.Equal(expected, LocalLabDocumentStorage.StoragePath(new LabReportOptions { SyntheticDevelopmentEnabled = true }));
        Assert.Equal(expected, LocalLabDocumentStorage.StoragePath(new LabReportOptions { SyntheticDevelopmentEnabled = true, LocalStoragePath = "  " }));
        Assert.True(Path.IsPathFullyQualified(expected));
        var custom = Path.Combine(Path.GetTempPath(), "custom-lab-root");
        Assert.Equal(custom, LocalLabDocumentStorage.StoragePath(new LabReportOptions { SyntheticDevelopmentEnabled = true, LocalStoragePath = custom }));
        // Without synthetic mode an empty path still means "not configured".
        Assert.Equal("", LocalLabDocumentStorage.StoragePath(new LabReportOptions()));
    }

    [Fact]
    public async Task UploadCapacityBoundsMemoryBeforeMultipartReadingAndReleasesOnFailure()
    {
        var capacity = new LabUploadCapacity();
        using var a = await capacity.Acquire(default); using var b = await capacity.Acquire(default);
        var denied = await Assert.ThrowsAsync<ResourceOperationException>(() => capacity.Acquire(default)); Assert.Equal(429, denied.StatusCode);
        b.Dispose(); b.Dispose(); using var next = await capacity.Acquire(default);
    }

    [Fact]
    public async Task PrivateStorageRejectsTraversalAndSweepsOnlyExpiredTemporaryFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "lab-storage-test-" + Guid.NewGuid().ToString("N"));
        var environment = new LabEnvironment("Development");
        var storage = new LocalLabDocumentStorage(Options.Create(new LabReportOptions { SyntheticDevelopmentEnabled = true, LocalStoragePath = root }), environment);
        try
        {
            var key = await storage.StoreAsync(Png(), default);
            await Assert.ThrowsAsync<ResourceOperationException>(() => storage.OpenAsync("../outside", default));
            await Assert.ThrowsAsync<ResourceOperationException>(() => storage.DeleteAsync("C:\\outside", default));
            var old = Path.Combine(root, new string('a', 64) + ".part"); var young = Path.Combine(root, new string('b', 64) + ".part");
            await File.WriteAllTextAsync(old, "synthetic"); await File.WriteAllTextAsync(young, "synthetic");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-24));
            await storage.SweepTemporaryAsync(DateTimeOffset.UtcNow, default);
            Assert.False(File.Exists(old)); Assert.True(File.Exists(young));
            await using var input = await storage.OpenAsync(key, default); Assert.Equal(Png(), await LabHttp.Bytes(input, 10000, default));
            Assert.Throws<InvalidOperationException>(() => new LocalLabDocumentStorage(Options.Create(new LabReportOptions { SyntheticDevelopmentEnabled = true, LocalStoragePath = environment.ContentRootPath }), environment));
        }
        finally { if (Directory.Exists(root) && Path.GetDirectoryName(root) == Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) && Path.GetFileName(root).StartsWith("lab-storage-test-")) Directory.Delete(root, true); }
    }

    [Fact]
    public void PdfsDeclaringScriptsLaunchActionsOrAttachmentsAreRejected()
    {
        Assert.Equal(200, LabDocumentInspector.Inspect(HandPdf("")).Status);
        Assert.Equal(200, LabDocumentInspector.Inspect(HandPdf("/OpenAction << /S /URI /URI (https://lab.example.test) >>")).Status);
        foreach (var active in new[]
        {
            "/OpenAction << /S /JavaScript /JS (app.alert 1) >>",
            "/OpenAction << /S /J#61vaScript /J#53 (app.alert 1) >>",
            "/OpenAction << /S /Launch /F (cmd.exe) >>",
            "/Names << /EmbeddedFiles << /Names [ (a.exe) 5 0 R ] >> >>",
            "/AcroForm << /Fields [] /XFA 5 0 R >>",
        })
            Assert.Equal(new LabDocumentInspection(422, Code: LabPdfActiveContent.Code), LabDocumentInspector.Inspect(HandPdf(active)));
    }

    [Fact]
    public void ImagesAreReencodedWithoutMetadataOrHiddenTrailingData()
    {
        var hidden = "<?php system($_GET['c']); ?>"u8.ToArray();
        var jpeg = WithOrientation(Page(SKEncodedImageFormat.Jpeg), 6).Concat(hidden).ToArray();
        var result = LabDocumentInspector.Inspect(jpeg);
        Assert.Equal(200, result.Status); Assert.Equal("image/jpeg", result.MediaType);
        Assert.NotNull(result.Content);
        Assert.Equal(-1, result.Content.AsSpan().IndexOf("Exif"u8)); Assert.Equal(-1, result.Content.AsSpan().IndexOf(hidden));
        using (var codec = SKCodec.Create(new MemoryStream(result.Content)))
        {   // The EXIF rotation is applied to the pixels, so the photo keeps its upright appearance.
            Assert.Equal((600, 800), (codec.Info.Width, codec.Info.Height));
            Assert.Equal(SKEncodedOrigin.TopLeft, codec.EncodedOrigin);
        }
        var png = LabDocumentInspector.Inspect(Png().Concat(hidden).ToArray());
        Assert.Equal("image/png", png.MediaType); Assert.Equal(-1, png.Content.AsSpan().IndexOf(hidden));
        Assert.Null(LabDocumentInspector.Inspect(Pdf(1)).Content);
    }

    [Fact]
    public void LargestReencodedImageFitsTheBoundedChildOutput()
    {
        var content = new byte[LabHttp.MaxFile]; Array.Fill(content, (byte)0xFB); // base64 of 0xFB bytes is "+/v7"
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new LabDocumentInspection(200, "image/png", Content: content), LabDocumentInspector.Output);
        Assert.True(json.Length <= LabDocumentInspector.MaxOutputBytes);
        Assert.Equal(content, System.Text.Json.JsonSerializer.Deserialize<LabDocumentInspection>(json)!.Content);
    }

    [Fact]
    public async Task UploadWakesTheScannerOnceWithoutWaitingForTheNextTick()
    {
        var signal = new LabDocumentScanSignal();
        signal.Wake(); signal.Wake(); // Coalesced: one pending pass.
        Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(5), default));
        Assert.False(await signal.WaitAsync(TimeSpan.FromMilliseconds(200), default));
    }

    [Fact]
    public void UploadsAreBoundedPerAccount()
    {
        using var capacity = new LabUploadCapacity(Options.Create(new LabReportOptions { UploadsPerMinute = 2, UploadsPerDay = 7 }));
        var user = Guid.NewGuid(); capacity.AcquireUser(user); capacity.AcquireUser(user);
        Assert.Equal(429, Assert.Throws<ResourceOperationException>(() => capacity.AcquireUser(user)).StatusCode);
        capacity.AcquireUser(Guid.NewGuid());
        Assert.Equal(7, capacity.PerDay);
    }

    // Minimal one-page PDF with a correct xref table; extra entries go into the catalog.
    internal static byte[] HandPdf(string catalogExtra)
    {
        var objects = new[]
        {
            $"<< /Type /Catalog /Pages 2 0 R {catalogExtra} >>",
            "<< /Type /Pages /Kids [ 3 0 R ] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [ 0 0 100 100 ] /Resources << >> >>",
            "<< /Length 0 >>\nstream\n\nendstream",
            "<< /Length 0 >>\nstream\n\nendstream",
        };
        var text = new StringBuilder("%PDF-1.7\n"); var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++) { offsets.Add(text.Length); text.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        // Object 5 is a neutral payload that the catalog extras may reference.
        var xref = text.Length; text.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) text.Append($"{offset:D10} 00000 n \n");
        text.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    // Inserts an APP1 EXIF segment carrying only the orientation tag after the JPEG SOI marker.
    internal static byte[] WithOrientation(byte[] jpeg, ushort orientation)
    {
        byte[] tiff = [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0];
        var payload = "Exif\0\0"u8.ToArray().Concat(tiff).ToArray();
        var length = (ushort)(payload.Length + 2);
        return jpeg[..2].Concat(new byte[] { 0xFF, 0xE1, (byte)(length >> 8), (byte)length }).Concat(payload).Concat(jpeg[2..]).ToArray();
    }

    internal static byte[] Png() => Page(SKEncodedImageFormat.Png);
    // Fictional "table": dark text-like bars on white, sharp enough to pass the photo quality gate.
    internal static byte[] Page(SKEncodedImageFormat format, int width = 800, int height = 600, float blur = 0, bool blank = false)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        surface.Canvas.Clear(SKColors.White);
        using var paint = new SKPaint { Color = SKColors.Black, ImageFilter = blur > 0 ? SKImageFilter.CreateBlur(blur, blur) : null };
        if (!blank)
            for (var y = 40; y < height - 40; y += 30)
                for (var x = 40; x < width - 80; x += 60) surface.Canvas.DrawRect(x, y, 40, 3, paint);
        using var image = surface.Snapshot(); using var data = image.Encode(format, 90); return data.ToArray();
    }
    internal static byte[] Pdf(int pages)
    { var builder = new PdfDocumentBuilder(); for (var i = 0; i < pages; i++) builder.AddPage(PageSize.A4); return builder.Build(); }
    // One blank 100x100 page, generated with bundled pypdf and an explicitly synthetic
    // password. No real document or person is represented by this encrypted fixture.
    internal static byte[] EncryptedPdf() => Convert.FromBase64String("JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovUHJvZHVjZXIgPDFjZDA4NzQ4MDM+Cj4+CmVuZG9iagoyIDAgb2JqCjw8Ci9UeXBlIC9QYWdlcwovQ291bnQgMQovS2lkcyBbIDQgMCBSIF0KPj4KZW5kb2JqCjMgMCBvYmoKPDwKL1R5cGUgL0NhdGFsb2cKL1BhZ2VzIDIgMCBSCj4+CmVuZG9iago0IDAgb2JqCjw8Ci9UeXBlIC9QYWdlCi9SZXNvdXJjZXMgPDwKPj4KL01lZGlhQm94IFsgMC4wIDAuMCAxMDAgMTAwIF0KL1BhcmVudCAyIDAgUgo+PgplbmRvYmoKNSAwIG9iago8PAovViAyCi9SIDMKL0xlbmd0aCAxMjgKL1AgNDI5NDk2NzI5MgovRmlsdGVyIC9TdGFuZGFyZAovTyA8YWJhNjE5NGY5ODI5ZWRhOTM3MTk0NDJjMjE5NTUwMTU3ZWQwNTBjMDRhZjRiYWMyZTEwOTkyMzY2MDcyZGU0MD4KL1UgPDkxNjIzNzA4YmJlMzAxNDg3OWY4Y2RmYzcxM2ZjNWEwMjhiZjRlNWU0ZTc1OGE0MTY0MDA0ZTU2ZmZmYTAxMDg+Cj4+CmVuZG9iagp4cmVmCjAgNgowMDAwMDAwMDAwIDY1NTM1IGYgCjAwMDAwMDAwMTUgMDAwMDAgbiAKMDAwMDAwMDA1OSAwMDAwMCBuIAowMDAwMDAwMTE4IDAwMDAwIG4gCjAwMDAwMDAxNjcgMDAwMDAgbiAKMDAwMDAwMDI2MSAwMDAwMCBuIAp0cmFpbGVyCjw8Ci9TaXplIDYKL1Jvb3QgMyAwIFIKL0luZm8gMSAwIFIKL0lEIFsgPDMwMzkzNTMzMzE2NjYzMzg2MTM3MzAzMTYzMzczMDYyMzc2MzM3MzIzMzMwMzAzNjM4MzUzNjMyMzYzODY0NjM+IDwzMDM5MzUzMzMxNjY2MzM4NjEzNzMwMzE2MzM3MzA2MjM3NjMzNzMyMzMzMDMwMzYzODM1MzYzMjM2Mzg2NDYzPiBdCi9FbmNyeXB0IDUgMCBSCj4+CnN0YXJ0eHJlZgo0NzYKJSVFT0YK");

    private sealed class LabEnvironment(string name) : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Synthetic";
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
