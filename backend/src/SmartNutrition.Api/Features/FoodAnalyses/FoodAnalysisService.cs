using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.FoodAnalyses;

internal sealed record FoodAnalysisWork(Guid Id, byte[] Image);
public sealed class FoodAnalysisQueue
{
    internal Channel<FoodAnalysisWork> Jobs { get; } = Channel.CreateBounded<FoodAnalysisWork>(new BoundedChannelOptions(2)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
}

public sealed class FoodAnalysisService(AppDbContext database, RelationshipAccessService access,
    FoodAnalysisQueue queue, GeminiFoodAnalysisClient gemini, IOptions<FoodAnalysisOptions> options, TimeProvider clock)
{
    internal Task<bool> HasExistingAsync(Guid clientId, Guid requestId, CancellationToken token) =>
        database.FoodAnalyses.AsNoTracking().AnyAsync(x => x.ClientId == clientId && x.RequestId == requestId, token);

    internal async Task<FoodAnalysisAcceptedResponse> CreateAsync(ProfileIdentity actor, Guid requestId,
        NormalizedFoodImage image, CancellationToken token)
    {
        var settings = options.Value;
        var now = RecordTime.Normalize(clock.GetUtcNow());
        var hash = Convert.ToHexStringLower(SHA256.HashData(image.Bytes));
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        // One schema-wide quota lock is also shared by API replicas. No provider call holds it.
        // Order: quota -> actor -> client; no existing module takes the quota lock in reverse.
        await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtextextended(current_schema() || ':food-analysis-quota', 0))", token);
        await access.LockActorAsync(actor, token); await access.LockClientAsync(actor.ClientId!.Value, token);
        await ExpireAsync(actor.ClientId.Value, now, token);
        var existing = await database.FoodAnalyses.AsNoTracking().SingleOrDefaultAsync(x => x.ClientId == actor.ClientId && x.RequestId == requestId, token);
        if (existing is not null)
        {
            if (existing.ImageSha256 != hash) throw new ResourceOperationException(409);
            await transaction.CommitAsync(token); return new(existing.Id, existing.Status);
        }
        if (!settings.Enabled) throw new ResourceOperationException(503);
        var minute = now.AddMinutes(-1); var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var recent = database.FoodAnalyses.Where(x => x.CreatedAt >= day || x.CreatedAt > minute);
        if (await recent.CountAsync(x => x.CreatedAt > minute, token) >= settings.ProjectRequestsPerMinute ||
            await recent.CountAsync(x => x.CreatedAt >= day, token) >= settings.ProjectRequestsPerDay ||
            await recent.CountAsync(x => x.ClientId == actor.ClientId && x.CreatedAt > minute, token) >= settings.UserRequestsPerMinute ||
            await recent.CountAsync(x => x.ClientId == actor.ClientId && x.CreatedAt >= day, token) >= settings.UserRequestsPerDay ||
            await database.FoodAnalyses.AnyAsync(x => x.ClientId == actor.ClientId && (x.Status == "pending" || x.Status == "processing"), token))
            throw new ResourceOperationException(429);
        var row = new FoodAnalysis { ClientId = actor.ClientId.Value, RequestId = requestId, CreatedAt = now,
            ExpiresAt = now.AddMinutes(2), ModelVersion = settings.Model, ImageSha256 = hash, ImageWidth = image.Width, ImageHeight = image.Height };
        database.FoodAnalyses.Add(row); await database.SaveChangesAsync(token); await transaction.CommitAsync(token);
        // Once accepted, execution is independent of an HTTP disconnect. A crash loses the
        // volatile image, never retries it; GET/reservation expires the durable metadata.
        var queuedImage = image.Bytes.ToArray();
        if (!queue.Jobs.Writer.TryWrite(new(row.Id, queuedImage)))
        {
            CryptographicOperations.ZeroMemory(queuedImage);
            await FailAsync(row.Id, "food_analysis_capacity_exceeded", null, CancellationToken.None);
            throw new ResourceOperationException(503);
        }
        return new(row.Id, "pending");
    }

    internal async Task<FoodAnalysisResponse> GetAsync(Guid clientId, Guid id, CancellationToken token)
    {
        await ExpireAsync(clientId, RecordTime.Normalize(clock.GetUtcNow()), token);
        var row = await database.FoodAnalyses.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ClientId == clientId, token)
            ?? throw new ResourceOperationException(404);
        var output = row.ResultJson is null ? null : JsonSerializer.Deserialize<ValidatedFoodAnalysis>(row.ResultJson, FoodAnalysisOutput.Json);
        return new(row.Id, row.Status, row.CreatedAt, row.CompletedAt, row.ModelVersion, row.PromptVersion,
            output?.Result.ImageAssessment, output?.Result.ImageQuality, output?.Result.Suggestions ?? [],
            output?.Result.Limitations ?? [], output?.Warnings ?? [], row.ErrorCode, row.ProviderStatusCode, true);
    }

    internal async Task ProcessAsync(FoodAnalysisWork work, CancellationToken token)
    {
        var now = RecordTime.Normalize(clock.GetUtcNow());
        var claimed = await database.FoodAnalyses.Where(x => x.Id == work.Id && x.Status == "pending" && x.ExpiresAt > now)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "processing"), token);
        if (claimed == 0) return;
        var row = await database.FoodAnalyses.AsNoTracking().SingleAsync(x => x.Id == work.Id, token);
        try
        {
            var output = await gemini.AnalyzeAsync(work.Image, row.ModelVersion, token);
            now = RecordTime.Normalize(clock.GetUtcNow());
            var json = JsonSerializer.Serialize(output, FoodAnalysisOutput.Json);
            await database.FoodAnalyses.Where(x => x.Id == work.Id && x.Status == "processing" && x.ExpiresAt > now)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "completed").SetProperty(x => x.CompletedAt, now)
                    .SetProperty(x => x.ResultJson, json), token);
        }
        catch (FoodAnalysisFailure error) { await FailAsync(work.Id, error.Code, error.ProviderStatusCode, CancellationToken.None); }
        catch (OperationCanceledException) { await FailAsync(work.Id, "food_analysis_cancelled", null, CancellationToken.None); }
    }

    internal Task<int> FailAsync(Guid id, string code, int? providerStatus, CancellationToken token) =>
        database.FoodAnalyses.Where(x => x.Id == id && (x.Status == "pending" || x.Status == "processing"))
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "failed").SetProperty(x => x.CompletedAt, RecordTime.Normalize(clock.GetUtcNow()))
                .SetProperty(x => x.ErrorCode, code).SetProperty(x => x.ProviderStatusCode, providerStatus), token);

    private Task<int> ExpireAsync(Guid clientId, DateTimeOffset now, CancellationToken token) =>
        database.FoodAnalyses.Where(x => x.ClientId == clientId && (x.Status == "pending" || x.Status == "processing") && x.ExpiresAt <= now)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "failed").SetProperty(x => x.CompletedAt, now)
                .SetProperty(x => x.ErrorCode, "food_analysis_interrupted"), token);
}

internal sealed class FoodAnalysisWorker(FoodAnalysisQueue queue, IServiceScopeFactory scopes, ILogger<FoodAnalysisWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var work in queue.Jobs.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<FoodAnalysisService>().ProcessAsync(work, stoppingToken);
                }
                catch (Exception)
                {
                    // Do not log exceptions/IDs, file data or model text. Stale metadata fails closed on GET.
                    logger.LogWarning("Food analysis execution could not be persisted.");
                }
                finally { CryptographicOperations.ZeroMemory(work.Image); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { while (queue.Jobs.Reader.TryRead(out var pending)) CryptographicOperations.ZeroMemory(pending.Image); }
    }
}
