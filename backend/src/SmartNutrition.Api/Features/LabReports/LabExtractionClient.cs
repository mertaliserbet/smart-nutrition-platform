using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace SmartNutrition.Api.Features.LabReports;

public sealed class LabAnalysisOptions
{
    public bool Enabled { get; set; }
    public string ServiceAddress { get; set; } = "";
    public string ServiceKey { get; set; } = "";
    internal bool Valid()
    {
        if (!Enabled) return true;
        if (ServiceKey.Length != 64 || ServiceKey.Any(c => c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')) ||
            !Uri.TryCreate(ServiceAddress, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/") return false;
        // The current U10 transport is loopback or TLS on a private address. DNS,
        // redirects, proxies and caller-provided addresses cannot widen that boundary.
        if (!IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip)) return false;
        if (IPAddress.IsLoopback(ip)) return uri.Scheme is "http" or "https";
        var bytes = ip.GetAddressBytes();
        var privateAddress = bytes.Length == 4 && (bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168) ||
            bytes.Length == 16 && (bytes[0] & 0xfe) == 0xfc;
        return uri.Scheme == "https" && privateAddress;
    }
}

public interface ILabExtractionClient
{
    Task<LabExtraction> ExtractAsync(byte[] bytes, LabReportDocument document, CancellationToken token);
}

public sealed class LabExtractionClient(HttpClient http, IOptions<LabAnalysisOptions> options) : ILabExtractionClient
{
    // U10: 15s upload, 240s worker wall limit, bounded worker/container teardown.
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(300);
    public async Task<LabExtraction> ExtractAsync(byte[] bytes, LabReportDocument document, CancellationToken token)
    {
        if (!options.Value.Enabled || !options.Value.Valid()) throw new LabExtractionException("ocr_unavailable");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(RequestTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(options.Value.ServiceAddress), "internal/extractions"));
            request.Headers.Add("x-service-key", options.Value.ServiceKey);
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(document.MediaType);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var max = response.StatusCode == HttpStatusCode.OK ? LabExtractionValidator.MaximumOutput : 4096;
            if (response.Content.Headers.ContentLength > max) throw new LabExtractionException("internal_error");
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
            var output = await ReadBounded(input, max, timeout.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                string? error = null;
                try { using var json = JsonDocument.Parse(output); error = json.RootElement.GetProperty("errorCode").GetString(); }
                catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { }
                throw new LabExtractionException(PublicError(error));
            }
            return LabExtractionValidator.Parse(output, document);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new LabExtractionException("processing_timeout"); }
        catch (HttpRequestException) { throw new LabExtractionException("ocr_unavailable"); }
        catch (IOException) { throw new LabExtractionException("ocr_unavailable"); }
    }

    internal static string PublicError(string? code) => code switch
    {
        "invalid_document" or "encrypted_document" or "size_limit_exceeded" or "page_limit_exceeded" or "pixel_limit_exceeded" or "render_limit_exceeded" => "invalid_document",
        "unsupported_transform" => "unsupported_document_layout",
        "processing_timeout" or "request_timeout" => "processing_timeout",
        "model_missing" or "model_hash_mismatch" or "model_incompatible" or "source_dependency_mismatch" or "ocr_unavailable" or "capacity_exceeded" or "isolation_unavailable" => "ocr_unavailable",
        _ => "internal_error"
    };

    private static async Task<byte[]> ReadBounded(Stream stream, int limit, CancellationToken token)
    {
        using var output = new MemoryStream(); var buffer = new byte[16384]; int count;
        while ((count = await stream.ReadAsync(buffer, token)) != 0)
        {
            if (output.Length + count > limit) throw new LabExtractionException("internal_error");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }
}

internal static class LabAnalysisRegistration
{
    internal static IServiceCollection AddLabAnalyses(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<LabAnalysisOptions>().Bind(configuration.GetSection("LabReports:Analyses"))
            .Validate(x => x.Valid(), "Lab extraction requires a private service address and service identity.").ValidateOnStart();
        services.AddOptions<LabGeminiOptions>().Bind(configuration.GetSection("LabReports:Gemini"))
            .Validate(x => x.Valid(), "Lab Gemini synthetic configuration is invalid.").ValidateOnStart();
        services.AddSingleton<LabSyntheticDocumentPolicy>();
        services.AddHttpClient<LabExtractionClient>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
            .RemoveAllLoggers();
        services.AddHttpClient<GeminiLabExtractionClient>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
            .RemoveAllLoggers();
        services.AddTransient<ILabExtractionClient, LabExtractionRouter>();
        services.AddScoped<LabAnalysisService>();
        services.AddScoped<LabAnalysisProcessor>();
        services.AddSingleton<LabReferenceRules>();
        services.AddHostedService<LabAnalysisWorker>();
        return services;
    }
}
