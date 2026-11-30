using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using SkiaSharp;
using SmartNutrition.Api.Features.FoodAnalyses;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Tests;

public sealed class FoodAnalysisTests
{
    internal static JsonObject Food() => JsonNode.Parse("""
        {"imageAssessment":"food","imageQuality":"usable","suggestions":[{
        "displayName":"Menemen","confidence":0.8,"quantityGrams":null,"portionRangeGrams":null,
        "portionBasis":"not_estimable","portionEvidence":"","preparation":"mixed",
        "alternatives":[{"displayName":"Domatesli yumurta","reason":"Tarif belirsiz."}],
        "uncertainties":["Yağ ve tarif bilinmiyor."],"visibleComponents":["Yumurta","Domates"]}],
        "limitations":["Fotoğraf tartım değildir."],"requiresUserReview":true}
        """)!.AsObject();

    [Fact]
    public void ValidRecognitionHasNoMeasuredMassOrNutrients()
    {
        var result = FoodAnalysisOutput.Parse(Food().ToJsonString());
        Assert.Equal("Menemen", Assert.Single(result.Result.Suggestions).DisplayName);
        Assert.Null(result.Result.Suggestions[0].QuantityGrams); Assert.Null(result.Result.Suggestions[0].PortionRangeGrams);
        Assert.True(result.Result.RequiresUserReview); Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("extra")][InlineData("missing")][InlineData("false_review")][InlineData("mass")]
    [InlineData("macro")][InlineData("confidence")][InlineData("confidence_string")]
    [InlineData("empty_name")][InlineData("long_name")][InlineData("many_items")]
    [InlineData("no_limitations")][InlineData("empty_limitation")][InlineData("empty_uncertainty")]
    [InlineData("bad_preparation")][InlineData("null_alternatives")]
    public void StrictSchemaRejectsMalformedOrUnsafeModelResults(string scenario)
    {
        var root = Food(); var item = root["suggestions"]![0]!;
        switch (scenario)
        {
            case "extra": root["instructions"] = "untrusted"; break;
            case "missing": root.Remove("limitations"); break;
            case "false_review": root["requiresUserReview"] = false; break;
            case "mass": item["quantityGrams"] = 200; break;
            case "macro": item["caloriesKcal"] = 500; break;
            case "confidence": item["confidence"] = 1.1; break;
            case "confidence_string": item["confidence"] = "0.8"; break;
            case "empty_name": item["displayName"] = " "; break;
            case "long_name": item["displayName"] = new string('x', 161); break;
            case "many_items": for (var i = 0; i < 12; i++) root["suggestions"]!.AsArray().Add(item.DeepClone()); break;
            case "no_limitations": root["limitations"] = new JsonArray(); break;
            case "empty_limitation": root["limitations"] = new JsonArray(" "); break;
            case "empty_uncertainty": item["uncertainties"] = new JsonArray(" "); break;
            case "bad_preparation": item["preparation"] = "baked"; break;
            case "null_alternatives": item["alternatives"] = null; break;
        }
        Assert.Equal("food_analysis_invalid_output", Assert.Throws<FoodAnalysisFailure>(() => FoodAnalysisOutput.Parse(root.ToJsonString())).Code);
    }

    [Theory]
    [InlineData("non_food")][InlineData("uncertain")][InlineData("poor")][InlineData("quality_uncertain")]
    [InlineData("empty_food")][InlineData("low_confidence")][InlineData("unknown_confidence")]
    [InlineData("range_no_scale")][InlineData("exact_range")][InlineData("inverted_range")]
    public void ContradictionsFailClosed(string scenario)
    {
        var root = Food(); var item = root["suggestions"]![0]!;
        switch (scenario)
        {
            case "non_food": case "uncertain": root["imageAssessment"] = scenario; break;
            case "poor": root["imageQuality"] = "poor"; break;
            case "quality_uncertain": root["imageQuality"] = "uncertain"; break;
            case "empty_food": root["suggestions"] = new JsonArray(); break;
            case "low_confidence": item["confidence"] = 0.2; item["uncertainties"] = new JsonArray(); break;
            case "unknown_confidence": item["confidence"] = null; item["uncertainties"] = new JsonArray(); break;
            default:
                item["portionRangeGrams"] = new JsonObject { ["low"] = scenario == "inverted_range" ? 300 : 100, ["high"] = scenario == "exact_range" ? 100 : 200 };
                if (scenario != "range_no_scale") { item["portionBasis"] = "visible_reference"; item["portionEvidence"] = "Tabak boyutu."; }
                break;
        }
        Assert.Equal("food_analysis_contradictory_output", Assert.Throws<FoodAnalysisFailure>(() => FoodAnalysisOutput.Parse(root.ToJsonString())).Code);
    }

    [Fact]
    public void ModelClaimOfVisibleScaleNeverBecomesVerifiedMass()
    {
        var root = Food(); var item = root["suggestions"]![0]!;
        item["portionRangeGrams"] = new JsonObject { ["low"] = 90, ["high"] = 180 };
        item["portionBasis"] = "visible_reference"; item["portionEvidence"] = "Tabak boyutu ve dilim sayısı.";
        var result = FoodAnalysisOutput.Parse(root.ToJsonString());
        Assert.Null(result.Result.Suggestions[0].PortionRangeGrams);
        Assert.Equal("not_estimable", result.Result.Suggestions[0].PortionBasis);
        Assert.Equal(["unverified_portion_estimate_discarded"], result.Warnings);
    }

    [Theory][InlineData("duplicate")][InlineData("component")]
    public void WholeDishAndItsVisibleComponentCannotBothBeAccepted(string scenario)
    {
        var root = Food(); var second = root["suggestions"]![0]!.DeepClone();
        second["displayName"] = scenario == "duplicate" ? "MENEMEN" : "YUMURTA";
        root["suggestions"]!.AsArray().Add(second);
        Assert.Equal("food_analysis_duplicate_components", Assert.Throws<FoodAnalysisFailure>(() => FoodAnalysisOutput.Parse(root.ToJsonString())).Code);
    }

    [Theory][InlineData("non_food", "usable")][InlineData("uncertain", "uncertain")][InlineData("food", "poor")]
    public void AbstentionIsAValidCompletedAnalysis(string assessment, string quality)
    {
        var root = Food(); root["imageAssessment"] = assessment; root["imageQuality"] = quality; root["suggestions"] = new JsonArray();
        Assert.Empty(FoodAnalysisOutput.Parse(root.ToJsonString()).Result.Suggestions);
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("{\"imageAssessment\":\"non_food\",\"imageAssessment\":\"food\"}")]
    public void InvalidAndDuplicateJsonIsRejected(string text) =>
        Assert.Throws<FoodAnalysisFailure>(() => FoodAnalysisOutput.Parse(text));

    [Fact]
    public void DuplicatePropertyInOtherwiseValidJsonIsRejected()
    {
        var valid = Food().ToJsonString();
        var duplicate = valid.Insert(1, "\"requiresUserReview\":false,");
        Assert.Throws<FoodAnalysisFailure>(() => FoodAnalysisOutput.Parse(duplicate));
    }

    [Theory]
    [InlineData(400,"gemini_request_rejected")][InlineData(429,"gemini_rate_limited")]
    [InlineData(503,"gemini_unavailable")][InlineData(401,"gemini_service_error")][InlineData(302,"gemini_service_error")]
    public async Task ProviderErrorsContainOnlyAllowlistedCodeAndStatus(int status, string code)
    {
        var handler = new FakeGemini((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            { Content = new StringContent("sensitive body must never escape") }));
        using var http = new HttpClient(handler);
        var service = new GeminiFoodAnalysisClient(http, Options.Create(new FoodAnalysisOptions { ApiKey = "synthetic-secret" }));
        var failure = await Assert.ThrowsAsync<FoodAnalysisFailure>(() => service.AnalyzeAsync([1], "gemini-3.5-flash-lite", default));
        Assert.Equal(code, failure.Code); Assert.DoesNotContain("sensitive", failure.ToString()); Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task TimeoutNetworkCancellationAndOversizedProviderResponsesAreBounded()
    {
        using var timeoutHttp = new HttpClient(new FakeGemini(async (_, token) => { await Task.Delay(Timeout.Infinite, token); return new(); }));
        var settings = Options.Create(new FoodAnalysisOptions { ApiKey = "synthetic", TimeoutSeconds = 1 });
        var timeout = await Assert.ThrowsAsync<FoodAnalysisFailure>(() => new GeminiFoodAnalysisClient(timeoutHttp, settings).AnalyzeAsync([1], "gemini-3.5-flash-lite", default));
        Assert.Equal("gemini_timeout", timeout.Code);
        using var networkHttp = new HttpClient(new FakeGemini((_, _) => throw new HttpRequestException("sensitive diagnostic")));
        var network = await Assert.ThrowsAsync<FoodAnalysisFailure>(() => new GeminiFoodAnalysisClient(networkHttp, settings).AnalyzeAsync([1], "gemini-3.5-flash-lite", default));
        Assert.Equal("gemini_unreachable", network.Code);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new GeminiFoodAnalysisClient(timeoutHttp, settings).AnalyzeAsync([1], "gemini-3.5-flash-lite", cancelled.Token));
        using var largeHttp = new HttpClient(new FakeGemini((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('x', 131073)) })));
        Assert.Equal("food_analysis_invalid_output", (await Assert.ThrowsAsync<FoodAnalysisFailure>(() => new GeminiFoodAnalysisClient(largeHttp, settings).AnalyzeAsync([1], "gemini-3.5-flash-lite", default))).Code);
    }

    [Fact]
    public async Task RequestSchemaAvoidsCountedArrayExpansionWithoutChangingLocalLimits()
    {
        var handler = new FakeGemini(async (request, cancellationToken) =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var schema = body.RootElement.GetProperty("generationConfig").GetProperty("responseJsonSchema");
            void CheckSchema(JsonElement node)
            {
                if (node.ValueKind != JsonValueKind.Object) return;
                Assert.False(node.TryGetProperty("minItems", out _));
                Assert.False(node.TryGetProperty("maxItems", out _));
                if (node.TryGetProperty("properties", out var properties))
                    foreach (var property in properties.EnumerateObject()) CheckSchema(property.Value);
                if (node.TryGetProperty("items", out var items)) CheckSchema(items);
            }
            CheckSchema(schema);
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            Assert.Contains(schema.GetProperty("required").EnumerateArray(), x => x.GetString() == "suggestions");
            return Reply(Food());
        });
        using var http = new HttpClient(handler);
        await new GeminiFoodAnalysisClient(http, Options.Create(new FoodAnalysisOptions { ApiKey = "synthetic" }))
            .AnalyzeAsync([1], "gemini-3.5-flash-lite", default);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("suggestions", 13)][InlineData("alternatives", 4)]
    [InlineData("uncertainties", 9)][InlineData("visibleComponents", 13)]
    [InlineData("limitations", 0)][InlineData("limitations", 9)]
    public void ProviderSchemaSimplificationPreservesEveryLocalArrayBound(string field, int count)
    {
        var root = Food();
        var array = field is "suggestions" or "limitations" ? root[field]!.AsArray() : root["suggestions"]![0]![field]!.AsArray();
        var sample = array[0]!.DeepClone();
        array.Clear();
        for (var i = 0; i < count; i++) array.Add(sample.DeepClone());
        Assert.Equal("food_analysis_invalid_output", Assert.Throws<FoodAnalysisFailure>(() => FoodAnalysisOutput.Parse(root.ToJsonString())).Code);
    }

    [Fact]
    public async Task RequestUsesPinnedGoogleHostHeaderAndSchemaWithoutIdentityOrTools()
    {
        var handler = new FakeGemini(async (request, cancellationToken) =>
        {
            Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent", request.RequestUri!.AbsoluteUri);
            Assert.Equal("synthetic-secret", Assert.Single(request.Headers.GetValues("x-goog-api-key")));
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()); var root = body.RootElement;
            Assert.False(root.TryGetProperty("tools", out _)); Assert.False(root.TryGetProperty("clientId", out _));
            var config = root.GetProperty("generationConfig"); Assert.Equal(4096, config.GetProperty("maxOutputTokens").GetInt32());
            Assert.Equal("application/json", config.GetProperty("responseMimeType").GetString()); Assert.True(config.TryGetProperty("responseJsonSchema", out _));
            Assert.Equal("image/jpeg", root.GetProperty("contents")[0].GetProperty("parts")[1].GetProperty("inlineData").GetProperty("mimeType").GetString());
            return Reply(Food());
        });
        using var http = new HttpClient(handler);
        await new GeminiFoodAnalysisClient(http, Options.Create(new FoodAnalysisOptions { ApiKey = "synthetic-secret" })).AnalyzeAsync([1], "gemini-3.5-flash-lite", default);
    }

    [Theory][InlineData("truncated")][InlineData("blocked")][InlineData("missing")][InlineData("json")][InlineData("tool")]
    public async Task IncompleteBlockedOrMalformedResponsesAreNotSuccess(string mode)
    {
        var envelope = JsonNode.Parse(await Reply(Food()).Content.ReadAsStringAsync())!;
        switch (mode)
        {
            case "truncated": envelope["candidates"]![0]!["finishReason"] = "MAX_TOKENS"; break;
            case "blocked": envelope["promptFeedback"] = new JsonObject { ["blockReason"] = "SAFETY" }; break;
            case "missing": envelope["candidates"] = new JsonArray(); break;
            case "json": envelope["candidates"]![0]!["content"]!["parts"]![0]!["text"] = "not JSON"; break;
            case "tool": envelope["candidates"]![0]!["content"]!["parts"] = new JsonArray(new JsonObject { ["functionCall"] = new JsonObject() }); break;
        }
        using var http = new HttpClient(new FakeGemini((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(envelope.ToJsonString()) })));
        await Assert.ThrowsAsync<FoodAnalysisFailure>(() => new GeminiFoodAnalysisClient(http, Options.Create(new FoodAnalysisOptions())).AnalyzeAsync([1], "gemini-3.5-flash-lite", default));
    }

    [Fact]
    public void NormalizationResizesAndStripsMetadataAndAppendedContent()
    {
        var original = Image(2000, 1000).Concat(Encoding.UTF8.GetBytes("synthetic GPS and appended payload")).ToArray();
        var result = FoodImageNormalizer.Decode(original);
        Assert.Equal(200, result.Status); Assert.Equal(1600, result.Width); Assert.Equal(800, result.Height);
        Assert.DoesNotContain("synthetic GPS", Encoding.Latin1.GetString(result.Bytes!));
        using var data = SKData.CreateCopy(result.Bytes!); using var codec = SKCodec.Create(data);
        Assert.Equal(SKEncodedImageFormat.Jpeg, codec.EncodedFormat); Assert.Equal(SKEncodedOrigin.TopLeft, codec.EncodedOrigin);
    }

    [Theory]
    [InlineData("SAFETY")][InlineData("PROHIBITED_CONTENT")][InlineData("BLOCKLIST")][InlineData("SPII")][InlineData("RECITATION")]
    [InlineData("IMAGE_SAFETY")][InlineData("IMAGE_PROHIBITED_CONTENT")][InlineData("IMAGE_RECITATION")][InlineData("ESCALATION")][InlineData("PUP_LIMITED_DISABLED")]
    public async Task CandidateContentBlocksHaveTheirOwnFailureCategory(string reason)
    {
        using var response=Reply(Food()); var envelope=JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        envelope["candidates"]![0]!["finishReason"]=reason;
        using var http=new HttpClient(new FakeGemini((_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content=new StringContent(envelope.ToJsonString())})));
        var error=await Assert.ThrowsAsync<FoodAnalysisFailure>(()=>new GeminiFoodAnalysisClient(http,Options.Create(new FoodAnalysisOptions())).AnalyzeAsync([1],"gemini-3.5-flash-lite",default));
        Assert.Equal("gemini_content_blocked",error.Code);
    }

    [Theory][InlineData("MAX_TOKENS")][InlineData("CONTINUATION")][InlineData("OTHER")][InlineData("MALFORMED_RESPONSE")]
    public async Task IncompleteAndOtherFinishesAreNotMisreportedAsContentBlocks(string reason)
    {
        using var response=Reply(Food()); var envelope=JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        envelope["candidates"]![0]!["finishReason"]=reason;
        using var http=new HttpClient(new FakeGemini((_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content=new StringContent(envelope.ToJsonString())})));
        var error=await Assert.ThrowsAsync<FoodAnalysisFailure>(()=>new GeminiFoodAnalysisClient(http,Options.Create(new FoodAnalysisOptions())).AnalyzeAsync([1],"gemini-3.5-flash-lite",default));
        Assert.Equal("gemini_incomplete_output",error.Code);
    }

    [Theory][InlineData(true)][InlineData(false)]
    public async Task ExplicitSafetyRatingsBlockPromptOrCandidateEvenIfTextIsPresent(bool prompt)
    {
        using var response=Reply(Food()); var envelope=JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        if(prompt) envelope["promptFeedback"]=new JsonObject();
        var target=prompt?envelope["promptFeedback"]!:envelope["candidates"]![0]!;
        target["safetyRatings"]=new JsonArray(new JsonObject { ["blocked"]=true });
        using var http=new HttpClient(new FakeGemini((_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content=new StringContent(envelope.ToJsonString())})));
        Assert.Equal("gemini_content_blocked",(await Assert.ThrowsAsync<FoodAnalysisFailure>(()=>new GeminiFoodAnalysisClient(http,Options.Create(new FoodAnalysisOptions())).AnalyzeAsync([1],"gemini-3.5-flash-lite",default))).Code);
    }

    [Fact]
    public async Task UnspecifiedPromptBlockReasonDoesNotRejectACompleteValidResult()
    {
        using var response=Reply(Food()); var envelope=JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        envelope["promptFeedback"]=new JsonObject { ["blockReason"]="BLOCK_REASON_UNSPECIFIED" };
        using var http=new HttpClient(new FakeGemini((_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content=new StringContent(envelope.ToJsonString())})));
        Assert.Single((await new GeminiFoodAnalysisClient(http,Options.Create(new FoodAnalysisOptions())).AnalyzeAsync([1],"gemini-3.5-flash-lite",default)).Result.Suggestions);
    }

    [Fact]
    public void DecoderRejectsBrokenUnsupportedAndExcessPixelContent()
    {
        Assert.Equal(415, FoodImageNormalizer.Decode("not an image"u8.ToArray()).Status);
        Assert.Equal(422, FoodImageNormalizer.Decode(Image(4000, 3001)).Status);
        var png = Image(); Assert.NotEqual(200, FoodImageNormalizer.Decode(png[..(png.Length / 2)]).Status);
    }

    [Theory]
    [InlineData(1)][InlineData(2)][InlineData(3)][InlineData(4)]
    [InlineData(5)][InlineData(6)][InlineData(7)][InlineData(8)]
    public void ExifOrientationIsAppliedBeforeMetadataRemoval(int orientation)
    {
        using var bitmap = new SKBitmap(128, 96); using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 85);
        var jpeg = encoded.ToArray();
        byte[] exif = [0xff,0xe1,0,34, (byte)'E',(byte)'x',(byte)'i',(byte)'f',0,0,
            (byte)'I',(byte)'I',42,0,8,0,0,0,1,0,0x12,1,3,0,1,0,0,0,(byte)orientation,0,0,0,0,0,0,0];
        var withExif = jpeg[..2].Concat(exif).Concat(jpeg[2..]).ToArray();
        var result = FoodImageNormalizer.Decode(withExif); Assert.Equal(200, result.Status);
        Assert.Equal(orientation >= 5 ? 96 : 128, result.Width); Assert.Equal(orientation >= 5 ? 128 : 96, result.Height);
        using var data = SKData.CreateCopy(result.Bytes!); using var codec = SKCodec.Create(data);
        Assert.Equal(SKEncodedOrigin.TopLeft, codec.EncodedOrigin);
    }

    [Fact]
    public async Task DecoderChildDoesNotNeedApplicationSettingsOrTemporaryFiles()
    {
        var result = await new FoodImageNormalizer().NormalizeAsync(Image(), default);
        Assert.Equal(128, result.Width); Assert.Equal(96, result.Height); Assert.NotEmpty(result.Bytes);
    }

    internal static byte[] Image(int width = 128, int height = 96, bool alternate = false)
    {
        using var bitmap = new SKBitmap(width, height); using var canvas = new SKCanvas(bitmap); canvas.Clear(alternate ? SKColors.Green : SKColors.Orange);
        using var image = SKImage.FromBitmap(bitmap); using var data = image.Encode(SKEncodedImageFormat.Png, 100); return data.ToArray();
    }
    internal static HttpResponseMessage Reply(JsonNode food) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(new { candidates = new[] { new { finishReason = "STOP", content = new { parts = new[] { new { text = food.ToJsonString() } } } } } }), Encoding.UTF8, "application/json") };
}

internal sealed class FakeGemini(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    private int _calls;
    internal int Calls => Volatile.Read(ref _calls);
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    { Interlocked.Increment(ref _calls); return respond(request, token); }
}
