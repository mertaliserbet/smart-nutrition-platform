using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace SmartNutrition.Api.Features.LabReports;

public sealed class GeminiLabExtractionClient(HttpClient http, IOptions<LabGeminiOptions> options,
    LabSyntheticDocumentPolicy synthetic, ILogger<GeminiLabExtractionClient> logger)
{
    public async Task<LabExtraction> ExtractAsync(byte[] bytes, LabReportDocument document, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var settings = options.Value;
        if (!settings.Enabled || !settings.Valid()) throw new LabExtractionException("ocr_unavailable");
        synthetic.RequireBytes(bytes, document);
        if (bytes.Length > settings.MaximumFileBytes || (document.PageCount ?? 1) > settings.MaximumPages)
            throw new LabExtractionException("invalid_document");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        var timer = Stopwatch.StartNew(); var attempts = 0;
        try
        {
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                using var request = new HttpRequestMessage(HttpMethod.Post,
                    "https://generativelanguage.googleapis.com/v1beta/models/" + Uri.EscapeDataString(settings.Model) + ":generateContent");
                request.Headers.Add("x-goog-api-key", settings.ApiKey);
                request.Content = JsonContent.Create(new
                {
                    systemInstruction = new { parts = new[] { new { text = LabGeminiOutput.Prompt } } },
                    contents = new[] { new { role = "user", parts = new object[] {
                        new { text = "Transcribe the attached synthetic laboratory document." },
                        new { inlineData = new { mimeType = document.MediaType, data = Convert.ToBase64String(bytes) } } } } },
                    generationConfig = new { responseMimeType = "application/json", responseJsonSchema = LabGeminiOutput.Schema,
                        maxOutputTokens = settings.MaximumOutputTokens }
                });
                await request.Content.LoadIntoBufferAsync(deadline.Token);
                attempts++;
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                if (!response.IsSuccessStatusCode)
                {
                    // Never read provider error bodies: they can echo documents/keys.
                    if (attempts <= settings.MaximumRetries && Transient(response.StatusCode))
                    {
                        await Task.Delay(settings.RetryDelayMilliseconds, deadline.Token); continue;
                    }
                    throw new LabExtractionException("ocr_unavailable", "provider_http_" + (int)response.StatusCode);
                }
                var body = await ReadBounded(response.Content, deadline.Token);
                using var json = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 24 });
                var root = json.RootElement; Unique(root);
                if (root.TryGetProperty("promptFeedback", out var feedback) &&
                    (Blocked(feedback) || feedback.TryGetProperty("blockReason", out var block) && block.GetString() is { Length: > 0 } reason && reason != "BLOCK_REASON_UNSPECIFIED"))
                    throw new LabExtractionException("ocr_unavailable");
                var candidates = root.GetProperty("candidates");
                if (candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() != 1) throw new JsonException();
                var candidate = candidates[0];
                if (Blocked(candidate) || candidate.GetProperty("finishReason").GetString() != "STOP") throw new JsonException();
                var parts = candidate.GetProperty("content").GetProperty("parts");
                if (parts.ValueKind != JsonValueKind.Array || parts.GetArrayLength() != 1 ||
                    parts[0].TryGetProperty("thought", out var thought) && thought.GetBoolean() ||
                    parts[0].EnumerateObject().Any(x => x.Name is not ("text" or "thought" or "thoughtSignature"))) throw new JsonException();
                var result = LabGeminiOutput.Parse(parts[0].GetProperty("text").GetString()!, document, settings.Model, LabGeminiOutput.PdfPageText(bytes, document));
                var inputTokens = Usage(root, "promptTokenCount"); var outputTokens = Usage(root, "candidatesTokenCount");
                var thinkingTokens = Usage(root, "thoughtsTokenCount");
                var evidence = JsonNode.Parse(result.Json)!;
                evidence["metrics"] = new JsonObject { ["inputTokens"] = inputTokens, ["outputTokens"] = outputTokens,
                    ["thinkingTokens"] = thinkingTokens, ["httpAttempts"] = attempts, ["elapsedMilliseconds"] = timer.ElapsedMilliseconds };
                // IDs, paths, document hashes, prompts, responses and health content
                // are deliberately absent from operational logging.
                logger.LogInformation("Lab provider completed: attempts {Attempts}, input tokens {InputTokens}, output tokens {OutputTokens}, thinking tokens {ThinkingTokens}, elapsed ms {ElapsedMs}.",
                    attempts, inputTokens, outputTokens, thinkingTokens, timer.ElapsedMilliseconds);
                return LabExtractionValidator.Parse(Encoding.UTF8.GetBytes(evidence.ToJsonString()), document);
            }
        }
        catch (LabExtractionException) { throw; }
        // Unknown transport outcomes are not retried, to avoid another billable call.
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new LabExtractionException("processing_timeout"); }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            var diagnostic = e.InnerException is System.Net.Sockets.SocketException socket ? "provider_socket_" + socket.SocketErrorCode
                : e.InnerException is System.Security.Authentication.AuthenticationException ? "provider_tls_unavailable" : "provider_transport_unavailable";
            throw new LabExtractionException("ocr_unavailable", diagnostic);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or ArgumentException)
        { throw new LabExtractionException("internal_error"); }
    }

    private static bool Transient(HttpStatusCode status) => (int)status is 429 or 500 or 502 or 503 or 504;
    private static bool Blocked(JsonElement element) => element.TryGetProperty("safetyRatings", out var ratings) &&
        ratings.EnumerateArray().Any(x => x.TryGetProperty("blocked", out var blocked) && blocked.GetBoolean());
    private static int? Usage(JsonElement root, string field)
    {
        if (!root.TryGetProperty("usageMetadata", out var usage) || !usage.TryGetProperty(field, out var element)) return null;
        return element.TryGetInt32(out var value) && value is >= 0 and <= 100_000_000 ? value : throw new JsonException();
    }
    private static void Unique(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject()) { if (!names.Add(property.Name)) throw new JsonException(); Unique(property.Value); }
        }
        else if (element.ValueKind == JsonValueKind.Array) foreach (var child in element.EnumerateArray()) Unique(child);
    }
    private static async Task<byte[]> ReadBounded(HttpContent content, CancellationToken token)
    {
        if (content.Headers.ContentLength > LabGeminiOptions.MaximumResponseBytes) throw new LabExtractionException("internal_error");
        await using var stream = await content.ReadAsStreamAsync(token);
        using var output = new MemoryStream(); var buffer = new byte[16384]; int count;
        while ((count = await stream.ReadAsync(buffer, token)) != 0)
        {
            if (output.Length + count > LabGeminiOptions.MaximumResponseBytes) throw new LabExtractionException("internal_error");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }
}
