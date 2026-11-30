using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace SmartNutrition.Api.Features.FoodAnalyses;

public sealed class GeminiFoodAnalysisClient(HttpClient http, IOptions<FoodAnalysisOptions> options)
{
    internal async Task<ValidatedFoodAnalysis> AnalyzeAsync(byte[] image, string model, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.Value.TimeoutSeconds));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                "https://generativelanguage.googleapis.com/v1beta/models/" + Uri.EscapeDataString(model) + ":generateContent");
            request.Headers.Add("x-goog-api-key", options.Value.ApiKey);
            request.Content = JsonContent.Create(new
            {
                systemInstruction = new { parts = new[] { new { text = FoodAnalysisOutput.Prompt } } },
                contents = new[] { new { role = "user", parts = new object[] {
                    new { text = "Görüntüyü yemek tanıma şemasına göre değerlendir." },
                    new { inlineData = new { mimeType = "image/jpeg", data = Convert.ToBase64String(image) } } } } },
                generationConfig = new { maxOutputTokens = 4096, responseMimeType = "application/json", responseJsonSchema = FoodAnalysisOutput.ProviderSchema }
            });
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                // Provider errors can echo input/credentials. Never parse, persist or log their bodies.
                throw new FoodAnalysisFailure(status switch { 400 => "gemini_request_rejected", 429 => "gemini_rate_limited",
                    503 => "gemini_unavailable", _ => "gemini_service_error" }, status is >= 400 and <= 599 ? status : null);
            }
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var bytes = await FoodImageUpload.ReadBoundedAsync(stream, 131072, timeout.Token, provider: true);
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 24 });
            var root = document.RootElement;
            if (root.TryGetProperty("promptFeedback", out var feedback) && feedback.TryGetProperty("blockReason", out _))
                throw new FoodAnalysisFailure("gemini_content_blocked");
            if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() != 1)
                throw new FoodAnalysisFailure("food_analysis_invalid_output");
            var candidate = candidates[0];
            if (!candidate.TryGetProperty("finishReason", out var reason) || reason.GetString() != "STOP")
                throw new FoodAnalysisFailure("gemini_incomplete_output");
            var parts = candidate.GetProperty("content").GetProperty("parts");
            var texts = parts.EnumerateArray().Where(x => !x.TryGetProperty("thought", out var thought) || !thought.GetBoolean()).ToArray();
            if (texts.Length != 1 || !texts[0].TryGetProperty("text", out var text))
                throw new FoodAnalysisFailure("food_analysis_invalid_output");
            return FoodAnalysisOutput.Parse(text.GetString()!);
        }
        catch (FoodAnalysisFailure) { throw; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new FoodAnalysisFailure("gemini_timeout"); }
        catch (HttpRequestException) { throw new FoodAnalysisFailure("gemini_unreachable"); }
        catch (IOException) { throw new FoodAnalysisFailure("gemini_unreachable"); }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { throw new FoodAnalysisFailure("food_analysis_invalid_output"); }
    }
}
