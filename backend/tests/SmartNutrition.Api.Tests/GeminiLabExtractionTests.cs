using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartNutrition.Api.Features.LabReports;

namespace SmartNutrition.Api.Tests;

public sealed class GeminiLabExtractionTests
{
    internal static byte[] Fixture() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "LabFixtures", "units-and-ambiguity.pdf"));
    internal static LabReportDocument Document(byte[] bytes) => new()
    {
        LabReportId = Guid.NewGuid(), MediaType = "application/pdf", PageCount = 1, Status = "clean",
        Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), SizeBytes = bytes.Length
    };
    internal static LabGeminiOptions Settings() => new() { Enabled = true, ApiKey = "synthetic-server-key", RetryDelayMilliseconds = 1 };
    internal static JsonObject Output(string? unit = "ng/L") => new()
    {
        ["rows"] = new JsonArray(new JsonObject
        {
            ["testName"] = "Sentetik B12", ["rawValue"] = "307", ["rawUnit"] = unit,
            ["rawReference"] = "180 - 820", ["sourceFlag"] = null, ["dateRaw"] = null,
            ["dateKind"] = "unknown", ["pageNumber"] = 1
        })
    };
    internal static string Envelope(JsonObject output, string finish = "STOP") => JsonSerializer.Serialize(new
    {
        candidates = new[] { new { finishReason = finish, content = new { parts = new[] { new { text = output.ToJsonString() } } } } },
        usageMetadata = new { promptTokenCount = 100, candidatesTokenCount = 40, thoughtsTokenCount = 0 }
    });
    internal static GeminiLabExtractionClient Client(HttpMessageHandler handler, LabGeminiOptions? settings = null, string environment = "Development") =>
        new(new HttpClient(handler), Options.Create(settings ?? Settings()), new LabSyntheticDocumentPolicy(new TestEnvironment(environment)),
            NullLogger<GeminiLabExtractionClient>.Instance);

    [Fact]
    public async Task OnlyKnownSyntheticBytesInDevelopmentCanReachProviderAndRequestContainsNoIdentity()
    {
        var calls = 0; var bytes = Fixture(); var doc = Document(bytes);
        var handler = new Reply(async (request, _) =>
        {
            calls++; Assert.Equal("generativelanguage.googleapis.com", request.RequestUri!.Host);
            Assert.DoesNotContain("key=", request.RequestUri.ToString());
            Assert.Equal("synthetic-server-key", Assert.Single(request.Headers.GetValues("x-goog-api-key")));
            Assert.Null(request.Headers.Authorization); Assert.False(request.Headers.Contains("Cookie"));
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var raw = payload.RootElement.GetProperty("contents")[0].GetProperty("parts")[1].GetProperty("inlineData");
            Assert.Equal(bytes, Convert.FromBase64String(raw.GetProperty("data").GetString()!));
            Assert.DoesNotContain(doc.LabReportId.ToString(), payload.RootElement.ToString());
            Assert.Contains("instructions", payload.RootElement.GetProperty("systemInstruction").ToString());
            Assert.False(payload.RootElement.TryGetProperty("tools", out var unusedTools));
            return Ok(Envelope(Output()));
        });
        var client = Client(handler); var result = await client.ExtractAsync(bytes, doc, default);
        var row = Assert.Single(result.Results); Assert.Equal("pending_review", row.ReviewStatus);
        Assert.Null(row.TestCode); Assert.Equal("unknown", row.Flag); Assert.Equal("ng/L", row.RawUnit);
        Assert.Contains("source_unit_unverified", row.WarningsJson); Assert.Contains("source_location_unverified", row.WarningsJson);
        Assert.Equal(307m, row.Value); Assert.Equal(180m, row.ReferenceLow); Assert.Equal(820m, row.ReferenceHigh);
        await Assert.ThrowsAsync<LabExtractionException>(() => Client(handler, environment: "Production").ExtractAsync(bytes, doc, default));
        await Assert.ThrowsAsync<LabExtractionException>(() => client.ExtractAsync("SYNTHETIC - actually untrusted bytes"u8.ToArray(), doc, default));
        var altered = bytes.ToArray(); altered[^1] ^= 1;
        await Assert.ThrowsAsync<LabExtractionException>(() => client.ExtractAsync(altered, Document(altered), default));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("1.234", null)] [InlineData("1,234", null)] [InlineData("1,234.50", null)]
    [InlineData("0,125", "0.125")] [InlineData("-0.25", "-0.25")] [InlineData("2,75E-2", "0.0275")]
    [InlineData("0", "0")] [InlineData("Negatif", null)] [InlineData("", null)]
    [InlineData("79228162514264337593543950336", null)]
    public void ServerParsesRawNumbersWithoutGuessingOrRounding(string raw, string? expected)
    {
        var output = Output(); output["rows"]![0]!["rawValue"] = raw;
        var row = LabGeminiOutput.Parse(output.ToJsonString(), Document(Fixture()), "test-model").Results.Single();
        Assert.Equal(expected is null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), row.Value);
        Assert.Equal(string.IsNullOrWhiteSpace(raw) ? null : raw, row.RawValue);
    }

    [Fact]
    public void WrongButValidUnitCannotBecomeClinicalIdentityOrVerifiedResult()
    {
        var row = LabGeminiOutput.Parse(Output("pg/L").ToJsonString(), Document(Fixture()), "test-model").Results.Single();
        Assert.Equal("pg/L", row.RawUnit); Assert.Null(row.TestCode); Assert.False(LabAnalyteUnits.Matches(row));
        Assert.Equal("unknown", new LabReferenceRules().Compare(row, false).Flag);
        Assert.Contains("source_unit_unverified", row.WarningsJson); Assert.Equal("pending_review", row.ReviewStatus);
    }

    [Fact]
    public void UnknownFieldsDuplicatesInventedCodesDatesAndInvalidPageNumbersAreRejected()
    {
        foreach (var field in new[] { "diagnosis", "testCode", "value", "confidence", "flag" })
        { var output = Output(); output["rows"]![0]![field] = "invented"; Assert.Throws<LabExtractionException>(() => Parse(output)); }
        var bad = Output(); bad["rows"]![0]!["pageNumber"] = 2; Assert.Throws<LabExtractionException>(() => Parse(bad));
        bad = Output(); bad["rows"]![0]!["testName"] = new string('x', 201); Assert.Throws<LabExtractionException>(() => Parse(bad));
        bad = Output(); bad["rows"]![0]!["rawUnit"] = "ng/L\0"; Assert.Throws<LabExtractionException>(() => Parse(bad));
        bad = Output(); bad["rows"]![0]!.AsObject().Remove("rawValue"); Assert.Throws<LabExtractionException>(() => Parse(bad));
        var duplicate = Output().ToJsonString().Replace("\"pageNumber\":1", "\"pageNumber\":1,\"pageNumber\":1");
        Assert.Throws<LabExtractionException>(() => LabGeminiOutput.Parse(duplicate, Document(Fixture()), "test-model"));
        Assert.Throws<LabExtractionException>(() => LabGeminiOutput.Parse("{\"rows\":[", Document(Fixture()), "test-model"));
    }

    [Theory]
    [InlineData("malformed", "internal_error", 1)] [InlineData("truncated", "internal_error", 1)]
    [InlineData("empty", "unsupported_document_layout", 1)] [InlineData("oversized", "internal_error", 1)]
    [InlineData("timeout", "processing_timeout", 1)] [InlineData("redirect", "ocr_unavailable", 1)]
    [InlineData("invalid", "ocr_unavailable", 1)] [InlineData("unavailable", "ocr_unavailable", 2)]
    [InlineData("limited", "ocr_unavailable", 2)]
    public async Task ProviderErrorsAreBoundedSanitizedAndNeverSuccessful(string mode, string code, int expectedCalls)
    {
        var calls = 0;
        var handler = new Reply((_, _) =>
        {
            calls++;
            if (mode == "timeout") throw new TaskCanceledException("Sensitive secret and health text");
            return Task.FromResult(mode switch
            {
                "malformed" => Ok("Sensitive invalid JSON"),
                "truncated" => Ok(Envelope(Output(), "MAX_TOKENS")),
                "empty" => Ok(Envelope(new JsonObject { ["rows"] = new JsonArray() })),
                "oversized" => Ok(new string('x', LabGeminiOptions.MaximumResponseBytes + 1)),
                _ => new HttpResponseMessage(mode switch { "redirect" => HttpStatusCode.Redirect, "invalid" => HttpStatusCode.BadRequest,
                    "limited" => HttpStatusCode.TooManyRequests, _ => HttpStatusCode.ServiceUnavailable }) { Content = new StringContent("Sensitive provider echo") }
            });
        });
        var error = await Assert.ThrowsAsync<LabExtractionException>(() => Client(handler).ExtractAsync(Fixture(), Document(Fixture()), default));
        Assert.Equal(code, error.Code); Assert.DoesNotContain("Sensitive", error.ToString()); Assert.Equal(expectedCalls, calls);
    }

    [Fact]
    public async Task CancellationAndDeadlineStopProviderWithoutRetry()
    {
        var calls = 0; var handler = new Reply(async (_, token) => { calls++; await Task.Delay(10000, token); return Ok(Envelope(Output())); });
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(handler).ExtractAsync(Fixture(), Document(Fixture()), cancelled.Token));
        Assert.Equal(0, calls);
        var options = Settings(); options.TimeoutSeconds = 1;
        Assert.Equal("processing_timeout", (await Assert.ThrowsAsync<LabExtractionException>(() => Client(handler, options).ExtractAsync(Fixture(), Document(Fixture()), default))).Code);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task DisabledFeatureAndFilePageLimitsMakeNoExternalRequest()
    {
        var calls = 0; var handler = new Reply((_, _) => { calls++; return Task.FromResult(Ok(Envelope(Output()))); });
        var disabled = Settings(); disabled.Enabled = false;
        Assert.Equal("ocr_unavailable", (await Assert.ThrowsAsync<LabExtractionException>(() => Client(handler, disabled).ExtractAsync(Fixture(), Document(Fixture()), default))).Code);
        var small = Settings(); small.MaximumFileBytes = Fixture().Length - 1;
        Assert.Equal("invalid_document", (await Assert.ThrowsAsync<LabExtractionException>(() => Client(handler, small).ExtractAsync(Fixture(), Document(Fixture()), default))).Code);
        var multipage = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "LabFixtures", "repeated-and-dates.pdf"));
        var document = Document(multipage); document.PageCount = 2;
        var pages = Settings(); pages.MaximumPages = 1;
        Assert.Equal("invalid_document", (await Assert.ThrowsAsync<LabExtractionException>(() => Client(handler, pages).ExtractAsync(multipage, document, default))).Code);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task RouterRetainsLocalExtractionWhenGeminiIsDisabled()
    {
        var bytes = Fixture(); var document = Document(bytes); var localCalls = 0; var geminiCalls = 0;
        var local = new LabExtractionClient(new HttpClient(new Reply((_, _) =>
        { localCalls++; return Task.FromResult(Ok(LabAnalysisTests.EvidenceFor(document).ToJsonString())); })),
            Options.Create(new LabAnalysisOptions { Enabled = true, ServiceAddress = "http://127.0.0.1:8097", ServiceKey = new string('a', 64) }));
        var external = Client(new Reply((_, _) => { geminiCalls++; return Task.FromResult(Ok(Envelope(Output()))); }));
        var router = new LabExtractionRouter(local, external, Options.Create(Settings()),
            new LabConsentPolicy(new TestEnvironment("Production"), Options.Create(new LabReportOptions())));
        Assert.Single((await router.ExtractAsync(bytes, document, default)).Results);
        Assert.Equal(1, localCalls); Assert.Equal(0, geminiCalls);
    }

    [Fact]
    public async Task TransientRetryKeepsTheSameInputAndReportsBoundedUsage()
    {
        var bodies = new List<byte[]>();
        var handler = new Reply(async (request, token) =>
        {
            bodies.Add(await request.Content!.ReadAsByteArrayAsync(token));
            return bodies.Count == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Ok(Envelope(Output()));
        });
        var result = await Client(handler).ExtractAsync(Fixture(), Document(Fixture()), default);
        Assert.Equal(2, bodies.Count); Assert.Equal(bodies[0], bodies[1]);
        using var evidence = JsonDocument.Parse(result.Json); var metrics = evidence.RootElement.GetProperty("metrics");
        Assert.Equal(2, metrics.GetProperty("httpAttempts").GetInt32()); Assert.Equal(100, metrics.GetProperty("inputTokens").GetInt32());
    }

    [Theory]
    [InlineData("2026-11-29", "2026-11-29")]
    [InlineData("29.11.2026", "2026-11-29")]
    [InlineData("2026-02-30", null)]
    [InlineData("01/02/26", null)]
    [InlineData("2026-11-29 12:00", null)]
    public void DatesPreserveRawTextAndNeverInferOffsetsOrAmbiguousDates(string raw, string? expected)
    {
        var output = Output(); output["rows"]![0]!["dateRaw"] = raw;
        var result = Parse(output).Results.Single(); Assert.Equal(raw, result.DateRaw); Assert.Null(result.SourceAt);
        Assert.Equal(expected, result.SourceDate?.ToString("yyyy-MM-dd"));
    }

    private static LabExtraction Parse(JsonObject output) => LabGeminiOutput.Parse(output.ToJsonString(), Document(Fixture()), "test-model");
    internal static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    internal sealed class Reply(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> run) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => run(request, token); }
    internal sealed class TestEnvironment(string name) : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Lab synthetic tests";
        public string WebRootPath { get; set; } = ""; public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = ""; public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
