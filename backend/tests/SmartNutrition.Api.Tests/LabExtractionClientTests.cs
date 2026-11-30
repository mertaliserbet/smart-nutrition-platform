using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using SmartNutrition.Api.Features.LabReports;

namespace SmartNutrition.Api.Tests;

public sealed class LabExtractionClientTests
{
    [Theory]
    [InlineData("http://127.0.0.1:8097", true)]
    [InlineData("https://10.20.30.40:8097", true)]
    [InlineData("https://[fd00::1]:8097", true)]
    [InlineData("http://10.20.30.40:8097", false)]
    [InlineData("https://8.8.8.8", false)]
    [InlineData("https://example.test", false)]
    [InlineData("http://127.0.0.1:8097/path", false)]
    [InlineData("http://user:pass@127.0.0.1:8097", false)]
    [InlineData("http://127.0.0.1:8097?secret=x", false)]
    public void ConfigurationCannotWidenPrivateTransportBoundary(string address, bool expected) =>
        Assert.Equal(expected, Settings(address).Valid());

    [Fact]
    public async Task AdapterSendsOnlyRawAuthorizedDocumentAndServiceIdentity()
    {
        var document = LabAnalysisTests.Document(); var bytes = Encoding.ASCII.GetBytes("%PDF-synthetic");
        var handler = new Reply(async (request, _) =>
        {
            Assert.Equal("http://127.0.0.1:8097/internal/extractions", request.RequestUri!.ToString());
            Assert.Equal(new string('a', 64), Assert.Single(request.Headers.GetValues("x-service-key")));
            Assert.Null(request.Headers.Authorization); Assert.False(request.Headers.Contains("Cookie")); Assert.False(request.Headers.Contains("Origin"));
            Assert.Null(request.Content!.Headers.ContentDisposition); Assert.Equal("application/pdf", request.Content.Headers.ContentType!.MediaType);
            Assert.Equal(bytes, await request.Content.ReadAsByteArrayAsync());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(LabAnalysisTests.Evidence().ToJsonString()) };
        });
        var client = new LabExtractionClient(new HttpClient(handler), Options.Create(Settings()));
        Assert.Single((await client.ExtractAsync(bytes, document, default)).Results);
    }

    [Theory]
    [InlineData("capacity_exceeded", "ocr_unavailable")]
    [InlineData("model_missing", "ocr_unavailable")]
    [InlineData("model_hash_mismatch", "ocr_unavailable")]
    [InlineData("isolation_unavailable", "ocr_unavailable")]
    [InlineData("encrypted_document", "invalid_document")]
    [InlineData("page_limit_exceeded", "invalid_document")]
    [InlineData("processing_timeout", "processing_timeout")]
    [InlineData("Sensitive raw OCR exception", "internal_error")]
    public void ServiceErrorsAreAllowlisted(string serviceCode, string expected) => Assert.Equal(expected, LabExtractionClient.PublicError(serviceCode));

    [Fact]
    public async Task RedirectMalformedOversizedUnavailableAndTimedOutResponsesNeverBecomeSuccessful()
    {
        foreach (var mode in new[] { "redirect", "malformed", "oversized", "unavailable", "timeout" })
        {
            var calls = 0;
            var handler = new Reply((_, _) =>
            {
                calls++;
                if (mode == "unavailable") throw new HttpRequestException("Sensitive connection details");
                if (mode == "timeout") throw new TaskCanceledException("Sensitive timeout");
                var response = new HttpResponseMessage(mode == "redirect" ? HttpStatusCode.Redirect : HttpStatusCode.OK)
                { Content = new ByteArrayContent(mode == "oversized" ? new byte[LabExtractionValidator.MaximumOutput + 1] : Encoding.UTF8.GetBytes("invalid Sensitive body")) };
                if (mode == "redirect") response.Headers.Location = new Uri("https://example.test");
                return Task.FromResult(response);
            });
            var client = new LabExtractionClient(new HttpClient(handler), Options.Create(Settings()));
            var error = await Assert.ThrowsAsync<LabExtractionException>(() => client.ExtractAsync([], LabAnalysisTests.Document(), default));
            Assert.Equal(mode == "timeout" ? "processing_timeout" : mode == "unavailable" ? "ocr_unavailable" : "internal_error", error.Code);
            Assert.DoesNotContain("Sensitive", error.ToString()); Assert.Equal(1, calls);
        }
    }

    private static LabAnalysisOptions Settings(string address = "http://127.0.0.1:8097") => new() { Enabled = true, ServiceAddress = address, ServiceKey = new string('a', 64) };
    private sealed class Reply(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> run) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => run(request, token); }
}
