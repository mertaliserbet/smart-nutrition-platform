using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.FoodAnalyses;
using SmartNutrition.Api.Features.LabReports;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Tests;

public sealed class FoodAnalysisApiTests
{
    private const string Root = "/api/v1/food-analyses";

    [PostgresFact]
    public async Task AcceptedAnalysisCompletesAndNeverCreatesAMealOrLeaksImageOrProviderText()
    {
        var fake = Good(); await using var factory = await Factory(fake); var owner = await Seed(factory);
        using var client = await Bearer(factory, owner);
        using var response = await Post(client); Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString()); Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        var accepted = await response.Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>();
        var result = await Poll(client, accepted!.Id); Assert.Equal("completed", result.Status); Assert.True(result.RequiresUserReview);
        Assert.Equal("Menemen", Assert.Single(result.Suggestions).DisplayName); Assert.Null(result.Suggestions[0].QuantityGrams);
        Assert.Equal("gemini-3.5-flash-lite", result.ModelVersion); Assert.Equal(FoodAnalysisOutput.PromptVersion, result.PromptVersion);
        await using var db = factory.Database(); Assert.Equal(1, await db.FoodAnalyses.CountAsync()); Assert.Equal(0, await db.MealLogs.CountAsync());
        Assert.False(db.Database.HasPendingModelChanges());
        using var get = await client.GetAsync(response.Headers.Location); var json = await get.Content.ReadAsStringAsync();
        foreach (var secret in new[] { "synthetic-gemini-secret", "imageSha256", "base64", "caloriesKcal", "clientId", "requestId" })
            Assert.DoesNotContain(secret, json);
        Assert.DoesNotContain("synthetic-gemini-secret", factory.Logs); Assert.DoesNotContain("Yağ ve tarif", factory.Logs);
    }

    [PostgresFact]
    public async Task NonFoodPoorAndUncertainResultsCompleteWithoutSuggestions()
    {
        var call = 0;
        var fake = new FakeGemini((_, _) =>
        {
            var value = FoodAnalysisTests.Food(); value["suggestions"] = new JsonArray();
            var mode = Interlocked.Increment(ref call); value["imageAssessment"] = mode == 1 ? "non_food" : mode == 2 ? "food" : "uncertain";
            value["imageQuality"] = mode == 2 ? "poor" : "usable";
            return Task.FromResult(FoodAnalysisTests.Reply(value));
        });
        await using var factory = await Factory(fake); using var client = await Bearer(factory, await Seed(factory));
        foreach (var assessment in new[] { "non_food", "food", "uncertain" })
        {
            using var response = await Post(client); var accepted = await response.Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>();
            var result = await Poll(client, accepted!.Id); Assert.Equal("completed", result.Status); Assert.Empty(result.Suggestions); Assert.Equal(assessment, result.ImageAssessment);
        }
    }

    [PostgresFact]
    public async Task ProviderHttpAndInvalidJsonFailuresArePersistedAsSafeTechnicalCodes()
    {
        foreach (var status in new[] { 400, 429, 503, 200 })
        {
            var fake = new FakeGemini((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
                { Content = new StringContent("private provider diagnostic synthetic-secret") }));
            await using var factory = await Factory(fake); using var client = await Bearer(factory, await Seed(factory));
            using var response = await Post(client); Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var accepted = await response.Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>(); var result = await Poll(client, accepted!.Id);
            Assert.Equal("failed", result.Status); Assert.Empty(result.Suggestions); Assert.Empty(result.Limitations);
            Assert.Equal(status == 200 ? null : (int?)status, result.ProviderStatusCode);
            Assert.Equal(status switch { 400 => "gemini_request_rejected", 429 => "gemini_rate_limited", 503 => "gemini_unavailable", _ => "food_analysis_invalid_output" }, result.ErrorCode);
            Assert.DoesNotContain("private provider diagnostic", factory.Logs);
            await using var db = factory.Database(); Assert.Null((await db.FoodAnalyses.SingleAsync()).ResultJson); Assert.Equal(0, await db.MealLogs.CountAsync());
        }
    }

    [PostgresFact]
    public async Task ContradictoryAndDuplicateComponentsFailWithoutPartialSuggestions()
    {
        foreach (var duplicate in new[] { false, true })
        {
            var value = FoodAnalysisTests.Food();
            if (duplicate)
            {
                var component = value["suggestions"]![0]!.DeepClone(); component["displayName"] = "Yumurta";
                value["suggestions"]!.AsArray().Add(component);
            }
            else value["imageQuality"] = "poor";
            var fake = new FakeGemini((_, _) => Task.FromResult(FoodAnalysisTests.Reply(value)));
            await using var factory = await Factory(fake); using var client = await Bearer(factory, await Seed(factory));
            using var response = await Post(client); var accepted = await response.Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>();
            var result = await Poll(client, accepted!.Id); Assert.Equal("failed", result.Status); Assert.Empty(result.Suggestions);
            Assert.Equal(duplicate ? "food_analysis_duplicate_components" : "food_analysis_contradictory_output", result.ErrorCode);
        }
    }

    [PostgresFact]
    public async Task OwnershipAuthenticationProfileAndStrictInputAreEnforced()
    {
        var fake = Good(); await using var factory = await Factory(fake);
        using var owner = await Bearer(factory, await Seed(factory)); using var other = await Bearer(factory, await Seed(factory));
        using var created = await Post(owner); var accepted = await created.Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>();
        await Poll(owner, accepted!.Id);
        using var foreign = await other.GetAsync(Root + "/" + accepted.Id); Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var missing = await owner.GetAsync(Root + "/" + Guid.NewGuid()); Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var anonymous = factory.Client(false); using var noAuth = await Post(anonymous); Assert.Equal(HttpStatusCode.Unauthorized, noAuth.StatusCode);
        using var cookieOnly = factory.Client(false); cookieOnly.DefaultRequestHeaders.Add("Cookie", "__Host-smart-nutrition-session=invalid");
        using var noBearer = await cookieOnly.GetAsync(Root + "/" + accepted.Id); Assert.Equal(HttpStatusCode.Unauthorized, noBearer.StatusCode);
        owner.DefaultRequestHeaders.Add("Cookie", "__Host-smart-nutrition-session=invalid");
        using var mixed = await owner.GetAsync(Root + "/" + accepted.Id); Assert.Equal(HttpStatusCode.BadRequest, mixed.StatusCode);
        owner.DefaultRequestHeaders.Remove("Cookie"); owner.DefaultRequestHeaders.Add("X-Profile-Context", "dietitian");
        using var wrongContext = await Post(owner); Assert.Equal(HttpStatusCode.Forbidden, wrongContext.StatusCode);
        owner.DefaultRequestHeaders.Remove("X-Profile-Context");
        using var extraQuery = await owner.GetAsync(Root + "/" + accepted.Id + "?clientId=" + Guid.NewGuid()); Assert.Equal(HttpStatusCode.BadRequest, extraQuery.StatusCode);
        using var bodyRequest = new HttpRequestMessage(HttpMethod.Get, Root + "/" + accepted.Id) { Content = JsonContent.Create(new { }) };
        using var getBody = await owner.SendAsync(bodyRequest); Assert.Equal(HttpStatusCode.BadRequest, getBody.StatusCode);
        using var noKeyRequest = new HttpRequestMessage(HttpMethod.Post, Root) { Content = Upload() };
        using var noKey = await owner.SendAsync(noKeyRequest); Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        Assert.Equal(1, fake.Calls);
    }

    [PostgresFact]
    public async Task InvalidFilesNeverReachProviderOrCreateAnalysisMetadata()
    {
        var fake = Good(); await using var factory = await Factory(fake); using var client = await Bearer(factory, await Seed(factory));
        foreach (var sample in new[] {
            (Bytes: "<script>bad</script>"u8.ToArray(), Type: "image/png", Status: HttpStatusCode.UnsupportedMediaType),
            (Bytes: FoodAnalysisTests.Image(), Type: "image/jpeg", Status: HttpStatusCode.UnsupportedMediaType),
            (Bytes: FoodAnalysisTests.Image()[..35], Type: "image/png", Status: HttpStatusCode.UnprocessableEntity),
            (Bytes: FoodAnalysisTests.Image(4000,3001), Type: "image/png", Status: HttpStatusCode.UnprocessableEntity),
            (Bytes: new byte[FoodImageUpload.MaxFileBytes+1], Type: "image/png", Status: HttpStatusCode.RequestEntityTooLarge),
            (Bytes: Array.Empty<byte>(), Type: "image/png", Status: HttpStatusCode.UnprocessableEntity) })
        {
            using var response = await Post(client, bytes: sample.Bytes, mediaType: sample.Type); Assert.Equal(sample.Status, response.StatusCode);
        }
        using var extra = Upload(); extra.Add(new StringContent("ignored?"), "clientId");
        using var extraRequest = new HttpRequestMessage(HttpMethod.Post, Root) { Content = extra }; extraRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var extraResponse = await client.SendAsync(extraRequest); Assert.Equal(HttpStatusCode.BadRequest, extraResponse.StatusCode);
        await using var db = factory.Database(); Assert.Equal(0, await db.FoodAnalyses.CountAsync()); Assert.Equal(0, fake.Calls);
    }

    [PostgresFact]
    public async Task ConcurrentAndRepeatedIdempotencyMakesOneProviderCallAndDetectsChangedContent()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new FakeGemini(async (_, token) => { await release.Task.WaitAsync(token); return FoodAnalysisTests.Reply(FoodAnalysisTests.Food()); });
        await using var factory = await Factory(fake); using var client = await Bearer(factory, await Seed(factory)); var key = Guid.NewGuid();
        var responses = await Task.WhenAll(Post(client, key), Post(client, key));
        try
        {
            Assert.All(responses, x => Assert.Equal(HttpStatusCode.Accepted, x.StatusCode));
            var first = await responses[0].Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>(); var second = await responses[1].Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>();
            Assert.Equal(first!.Id, second!.Id);
            using var conflict = await Post(client, key, FoodAnalysisTests.Image(alternate: true)); Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            release.SetResult(); await Poll(client, first.Id);
            using var repeated = await Post(client, key); Assert.Equal(HttpStatusCode.Accepted, repeated.StatusCode);
            Assert.Equal(1, fake.Calls); await using var db = factory.Database(); Assert.Equal(1, await db.FoodAnalyses.CountAsync());
        }
        finally { release.TrySetResult(); foreach (var response in responses) response.Dispose(); }
    }

    [PostgresFact]
    public async Task PerUserAndProjectQuotasAreAtomicAcrossConcurrentReservations()
    {
        var fake = Good(); await using var factory = await Factory(fake, x => { x.UserRequestsPerDay = 1; x.ProjectRequestsPerDay = 2; });
        using var one = await Bearer(factory, await Seed(factory)); using var two = await Bearer(factory, await Seed(factory)); using var three = await Bearer(factory, await Seed(factory));
        using var first = await Post(one); Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        await Poll(one, (await first.Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>())!.Id);
        using var userDenied = await Post(one); Assert.Equal(HttpStatusCode.TooManyRequests, userDenied.StatusCode);
        var responses = await Task.WhenAll(Post(two), Post(three));
        try { Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Accepted); Assert.Single(responses, x => x.StatusCode == HttpStatusCode.TooManyRequests); }
        finally { foreach (var response in responses) response.Dispose(); }
        await using var db = factory.Database(); Assert.Equal(2, await db.FoodAnalyses.CountAsync());
    }

    [PostgresFact]
    public async Task AcceptedJobSurvivesHttpDisconnectButServiceTimeoutFailsSafely()
    {
        var fake = new FakeGemini(async (_, token) => { await Task.Delay(Timeout.Infinite, token); return new(); });
        await using var factory = await Factory(fake, x => x.TimeoutSeconds = 1); using var client = await Bearer(factory, await Seed(factory));
        using var cts = new CancellationTokenSource(); using var request = new HttpRequestMessage(HttpMethod.Post, Root) { Content = Upload() };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString()); using var response = await client.SendAsync(request, cts.Token);
        var accepted = await response.Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>(); cts.Cancel();
        var result = await Poll(client, accepted!.Id); Assert.Equal("failed", result.Status); Assert.Equal("gemini_timeout", result.ErrorCode);
    }

    [PostgresFact]
    public async Task ExpiredWorkIsNotResentAndLateProviderResultsCannotOverwriteFailure()
    {
        var fake = Good(); await using var factory = await Factory(fake); var userId = await Seed(factory); using var client = await Bearer(factory, userId);
        await using var db = factory.Database(); var now = DateTimeOffset.UtcNow;
        var row = new FoodAnalysis { ClientId = await db.ClientProfiles.Where(x => x.UserId == userId).Select(x => x.Id).SingleAsync(), RequestId = Guid.NewGuid(),
            CreatedAt = now.AddMinutes(-5), ExpiresAt = now.AddMinutes(-3), Status = "processing", ModelVersion = "gemini-3.5-flash-lite", ImageSha256 = new string('a',64), ImageWidth=128,ImageHeight=96 };
        db.FoodAnalyses.Add(row); await db.SaveChangesAsync();
        var result = await client.GetFromJsonAsync<FoodAnalysisResponse>(Root + "/" + row.Id); Assert.Equal("failed", result!.Status); Assert.Equal("food_analysis_interrupted", result.ErrorCode);
        await using var scope = factory.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<FoodAnalysisService>().ProcessAsync(new(row.Id, [1]), default);
        Assert.Equal(0, fake.Calls);
    }

    [PostgresFact]
    public async Task NewMigrationPreservesCatalogAndLabDataAndRefusesPopulatedRollback()
    {
        await using var factory = await Factory(Good()); await using var db = factory.Database(); var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261130061355_AddFoodCatalog");
        var user = await Seed(factory); var clientId = await db.ClientProfiles.Where(x => x.UserId == user).Select(x => x.Id).SingleAsync();
        var now = DateTimeOffset.UtcNow; var lab = new LabReport { ClientId=clientId,CreatedByUserId=user,CreatedAt=now,UpdatedAt=now,LabName="Synthetic M9 laboratory" };
        db.LabReports.Add(lab); await db.SaveChangesAsync();
        var legacy = await LegacyFoodRow.InsertAsync(db);
        await migrator.MigrateAsync(); Assert.Equal(lab.Id, (await db.LabReports.SingleAsync()).Id); Assert.Equal(legacy, (await db.FoodItems.SingleAsync()).Id);
        await new SmartNutrition.Api.Features.FoodItems.FoodCatalogImporter(db).ImportAsync();
        var bundled = SmartNutrition.Api.Features.FoodItems.ProjectFoodCatalog.ReadBundled();
        using var client = await Bearer(factory, user); using var post = await Post(client); await Poll(client, (await post.Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>())!.Id);
        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync("20261130061355_AddFoodCatalog")); Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal(1, await db.FoodAnalyses.CountAsync()); Assert.Equal(bundled.Sum(x => x.Portions.Count), await db.FoodItemPortions.CountAsync()); Assert.False(db.Database.HasPendingModelChanges());
    }

    [PostgresFact]
    public async Task FeatureRemainsDisabledUnlessExplicitlyEnabledEvenWithAKey()
    {
        var fake = Good(); await using var factory = await Factory(fake, x => x.Enabled = false); using var client = await Bearer(factory, await Seed(factory));
        using var response = await Post(client); Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode); Assert.Equal(0, fake.Calls);
        await using var db = factory.Database(); Assert.Equal(0, await db.FoodAnalyses.CountAsync());
    }

    [PostgresFact]
    public async Task ExistingReceiptReplaysWhenDisabledOrNewUploadSlotsAreFullWithoutAnotherProviderCall()
    {
        var fake = Good(); await using var factory = await Factory(fake); var owner = await Seed(factory);
        using var client = await Bearer(factory, owner); using var other = await Bearer(factory, await Seed(factory));
        var key = Guid.NewGuid(); using var first = await Post(client, key);
        var accepted = (await first.Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>())!; await Poll(client, accepted.Id);
        var capacity = factory.Services.GetRequiredService<FoodAnalysisUploadCapacity>();
        using var one = await capacity.Acquire(default); using var two = await capacity.Acquire(default);
        using var replayAtCapacity = await Post(client, key); Assert.Equal(HttpStatusCode.Accepted, replayAtCapacity.StatusCode);
        Assert.Equal(accepted.Id,(await replayAtCapacity.Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>())!.Id);
        using var newAtCapacity = await Post(client); Assert.Equal(HttpStatusCode.TooManyRequests,newAtCapacity.StatusCode);
        var settings = factory.Services.GetRequiredService<IOptions<FoodAnalysisOptions>>().Value; settings.Enabled = false;
        using var replayDisabled = await Post(client, key); Assert.Equal(HttpStatusCode.Accepted,replayDisabled.StatusCode);
        Assert.Equal("completed",(await replayDisabled.Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>())!.Status);
        using var changed = await Post(client,key,FoodAnalysisTests.Image(alternate:true)); Assert.Equal(HttpStatusCode.Conflict,changed.StatusCode);
        using var newDisabled = await Post(client); Assert.Equal(HttpStatusCode.ServiceUnavailable,newDisabled.StatusCode);
        using var foreignKey = await Post(other,key); Assert.Equal(HttpStatusCode.ServiceUnavailable,foreignKey.StatusCode);
        Assert.Equal(1,fake.Calls); await using var db = factory.Database(); Assert.Equal(1,await db.FoodAnalyses.CountAsync());
    }

    [PostgresFact]
    public async Task CapacityFailureReceiptCanBeReplayedAfter503WhileProcessingRemainsDisabled()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new FakeGemini(async (_,token) => { entered.TrySetResult(); await release.Task.WaitAsync(token); return FoodAnalysisTests.Reply(FoodAnalysisTests.Food()); });
        await using var factory = await Factory(fake); var clients = new List<HttpClient>();
        try
        {
            for(var i=0;i<4;i++) clients.Add(await Bearer(factory,await Seed(factory)));
            using var first = await Post(clients[0]); Assert.Equal(HttpStatusCode.Accepted,first.StatusCode); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var queued1 = await Post(clients[1]); using var queued2 = await Post(clients[2]); Assert.Equal(HttpStatusCode.Accepted,queued1.StatusCode); Assert.Equal(HttpStatusCode.Accepted,queued2.StatusCode);
            var key = Guid.NewGuid(); using var rejected = await Post(clients[3],key); Assert.Equal(HttpStatusCode.ServiceUnavailable,rejected.StatusCode);
            factory.Services.GetRequiredService<IOptions<FoodAnalysisOptions>>().Value.Enabled=false;
            using var replay = await Post(clients[3],key); Assert.Equal(HttpStatusCode.Accepted,replay.StatusCode);
            var receipt = (await replay.Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>())!; Assert.Equal("failed",receipt.Status);
            var detail = await clients[3].GetFromJsonAsync<FoodAnalysisResponse>(Root+"/"+receipt.Id); Assert.Equal("food_analysis_capacity_exceeded",detail!.ErrorCode);
            Assert.Equal(1,fake.Calls); await using var db=factory.Database(); Assert.Equal(4,await db.FoodAnalyses.CountAsync());
        }
        finally { release.TrySetResult(); foreach(var client in clients)client.Dispose(); }
    }

    [PostgresFact]
    public async Task CandidateSafetyAndTokenLimitPersistDifferentSafeFailureCodes()
    {
        var reason="SAFETY";
        var fake=new FakeGemini((_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content=JsonContent.Create(new {candidates=new[] {new {finishReason=reason,content=new {parts=new[] {new {text="synthetic private candidate text"}}}}}})}));
        await using var factory=await Factory(fake); using var client=await Bearer(factory,await Seed(factory));
        foreach(var pair in new[] {("SAFETY","gemini_content_blocked"),("MAX_TOKENS","gemini_incomplete_output")})
        {
            reason=pair.Item1; using var post=await Post(client); var receipt=(await post.Content.ReadFromJsonAsync<FoodAnalysisAcceptedResponse>())!;
            var result=await Poll(client,receipt.Id); Assert.Equal("failed",result.Status); Assert.Equal(pair.Item2,result.ErrorCode); Assert.Empty(result.Suggestions);
        }
        Assert.DoesNotContain("synthetic private candidate text",factory.Logs);
    }

    private static FakeGemini Good() => new((_, _) => Task.FromResult(FoodAnalysisTests.Reply(FoodAnalysisTests.Food())));
    private static Task<RegistrationApiFactory> Factory(FakeGemini fake, Action<FoodAnalysisOptions>? configure = null) => RegistrationApiFactory.CreateAsync(labServices: services =>
    {
        services.PostConfigure<FoodAnalysisOptions>(x => { x.Enabled = true; x.ApiKey = "synthetic-gemini-secret"; x.UserRequestsPerMinute = 100;
            x.UserRequestsPerDay = 100; x.ProjectRequestsPerMinute = 100; x.ProjectRequestsPerDay = 100; configure?.Invoke(x); });
        services.AddHttpClient<GeminiFoodAnalysisClient>().ConfigurePrimaryHttpMessageHandler(() => fake).RemoveAllLoggers();
    });
    private static async Task<Guid> Seed(RegistrationApiFactory factory)
    {
        await using var db = factory.Database(); var user = new User(Guid.NewGuid(), Guid.NewGuid().ToString("N")+"@EXAMPLE.TEST",UserRole.Client,"synthetic food analysis password",DateTimeOffset.UtcNow,new PasswordHasher<User>());
        _ = new ClientProfile(Guid.NewGuid(),user,"Synthetic analysis client"); db.Users.Add(user); db.Entry(user).Property(x=>x.IsEmailVerified).CurrentValue=true; await db.SaveChangesAsync(); return user.Id;
    }
    private static async Task<HttpClient> Bearer(RegistrationApiFactory factory,Guid userId)
    {
        await using var db=factory.Database(); var user=await db.Users.SingleAsync(x=>x.Id==userId);
        var jwt=new JwtAccessTokenService(Options.Create(factory.Jwt.Options),TimeProvider.System).Issue(user);
        var client=factory.Client(false); client.DefaultRequestHeaders.Authorization=new("Bearer",jwt.AccessToken); return client;
    }
    private static MultipartFormDataContent Upload(byte[]? bytes=null,string mediaType="image/png")
    {
        var form=new MultipartFormDataContent(); var content=new ByteArrayContent(bytes??FoodAnalysisTests.Image()); content.Headers.ContentType=new MediaTypeHeaderValue(mediaType);
        form.Add(content,"image","untrusted-name.png"); return form;
    }
    private static async Task<HttpResponseMessage> Post(HttpClient client,Guid? key=null,byte[]? bytes=null,string mediaType="image/png")
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,Root) { Content=Upload(bytes,mediaType) }; request.Headers.Add("Idempotency-Key",(key??Guid.NewGuid()).ToString());
        return await client.SendAsync(request);
    }
    private static async Task<FoodAnalysisResponse> Poll(HttpClient client,Guid id)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while(true)
        {
            var result=await client.GetFromJsonAsync<FoodAnalysisResponse>(Root+"/"+id,timeout.Token);
            if(result!.Status is "completed" or "failed") return result;
            await Task.Delay(20,timeout.Token);
        }
    }
}
