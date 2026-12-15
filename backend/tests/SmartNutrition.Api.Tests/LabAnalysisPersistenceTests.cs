using System.Data.Common;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.FoodAnalyses;
using SmartNutrition.Api.Features.LabReports;
using SmartNutrition.Api.Features.MealLogs;
using SmartNutrition.Api.Features.Relationships;
using SmartNutrition.Api.Models;

namespace SmartNutrition.Api.Tests;

public sealed partial class LabReportApiTests
{
    [PostgresFact]
    public async Task U11MigrationPreservesU8CatalogAnalysisAndConfirmedMealEvidenceAndRejectsLossyDown()
    {
        await using var f = await AnalysisHost(new ExtractionFake());
        await using var db = f.Database(); var migrator = db.GetService<IMigrator>();
        const string previous = "20261130123952_AddFoodAnalysisMealConfirmation";
        await migrator.MigrateAsync(previous);
        var foodId = await LegacyFoodRow.InsertAsync(db);
        var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client");
        var report = await Upload(owner); await Authorize(f, p, owner, report);
        var now = RecordTime.Normalize(DateTimeOffset.UtcNow);
        var analysis = new FoodAnalysis { ClientId = p.Client.Id, RequestId = Guid.NewGuid(), Status = "completed", CreatedAt = now, CompletedAt = now,
            ExpiresAt = now.AddMinutes(2), ModelVersion = "synthetic-food-model", ImageSha256 = new string('a', 64), ImageWidth = 100, ImageHeight = 100,
            ResultJson = JsonSerializer.Serialize(new ValidatedFoodAnalysis(FoodAnalysisMealTests.Analysis(), []), FoodAnalysisOutput.Json) };
        db.FoodAnalyses.Add(analysis); var mealId = Guid.NewGuid();
        var meal = new MealLog(mealId, p.Client.Id, MealType.Lunch, now, RecordSource.AiAssisted, now,
            [new MealLogItem(Guid.NewGuid(), mealId, "Synthetic confirmed meal", true, quantityGrams: 100m, caloriesKcal: 12.3456789m, foodItemId: foodId)], foodAnalysisId: analysis.Id);
        meal.ConfirmFoodAnalysis(RecordTime.Normalize(now)); db.MealLogs.Add(meal); await db.SaveChangesAsync();
        var before = await ExistingU11Input(db);
        await migrator.MigrateAsync(); Assert.Equal(before, await ExistingU11Input(db));
        Assert.False(db.Database.HasPendingModelChanges()); Assert.Empty(await db.LabProcessingJobs.ToArrayAsync());
        using var expert = Bearer(f, p.Expert, "dietitian"); var job = await Start(expert, report.Id, 1);
        var rollback = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(previous)); Assert.Equal(PostgresErrorCodes.CheckViolation, rollback.SqlState);
        Assert.Equal(before, await ExistingU11Input(db)); Assert.Equal(job.Id, (await db.LabProcessingJobs.SingleAsync()).Id);
        // Partial unique, document/report FK, input version FK and position uniqueness
        // are exercised against PostgreSQL, not merely EF metadata.
        var original = await db.LabProcessingJobs.AsNoTracking().SingleAsync();
        db.LabProcessingJobs.Add(new LabProcessingJob { LabReportId = original.LabReportId, DocumentId = original.DocumentId,
            RequestedByUserId = original.RequestedByUserId, RelationshipId = original.RelationshipId, ConsentRecordId = original.ConsentRecordId,
            InputVersionNumber = 1, DocumentSha256 = original.DocumentSha256, CreatedAt = now });
        var duplicate = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync()); Assert.Equal(PostgresErrorCodes.UniqueViolation, ((PostgresException)duplicate.InnerException!).SqlState);
        db.ChangeTracker.Clear();
        var wrongVersion = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE lab_processing_jobs SET input_version_number = {42} WHERE id = {job.Id}"));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, wrongVersion.SqlState);
        await Process(f);
        var row = await db.LabResults.SingleAsync();
        var position = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO lab_results SELECT {Guid.NewGuid()}, lab_report_id, position, test_code, test_name, raw_value, value, comparator, raw_unit, unit, raw_reference, reference_low, reference_high, source_flag, flag, source_date, source_at, date_raw, date_kind, source, review_status, review_reason, warnings, source_anchors FROM lab_results WHERE id = {row.Id}"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, position.SqlState);
    }

    private static async Task<string> ExistingU11Input(AppDbContext db)
    {
        // Fixed table names, synthetic disposable schema; includes all M10 proof fields.
        var parts = new List<string>();
        foreach (var table in new[] { "lab_reports", "lab_report_documents", "lab_report_versions", "lab_report_shares", "consent_records", "data_sharing_permissions", "food_items", "food_item_portions", "food_analyses", "meal_logs", "meal_log_items" })
#pragma warning disable EF1002 // Fixed compile-time table allowlist above; never accepts user input.
            // The project food database migration only adds food_items.is_active/category to existing rows.
            parts.AddRange(await db.Database.SqlQueryRaw<string>(table == "food_items"
                ? "SELECT (to_jsonb(t) - 'is_active' - 'category')::text AS \"Value\" FROM food_items t ORDER BY id"
                : $"SELECT row_to_json(t)::text AS \"Value\" FROM {table} t ORDER BY id").ToListAsync());
#pragma warning restore EF1002
        return string.Join('\n', parts);
    }

    [PostgresFact]
    public async Task ResultPageKeepsAuthorizationCountRowsAndVersionInOneSnapshot()
    {
        var probe = new ResultReadProbe();
        await using var f = await Host(new TestScanner(), interceptor: probe, services: s =>
        {
            s.PostConfigure<LabAnalysisOptions>(o => { o.Enabled = true; o.ServiceAddress = "http://127.0.0.1:8097"; o.ServiceKey = new string('a', 64); });
            s.AddSingleton<ILabExtractionClient>(new ExtractionFake());
            foreach (var d in s.Where(x => x.ImplementationType == typeof(LabAnalysisWorker)).ToArray()) s.Remove(d);
        });
        var p = await Seed(f); using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var report = await Upload(owner); await Authorize(f, p, owner, report); await Start(expert, report.Id, 1); await Process(f);
        probe.Armed = true; var read = expert.GetAsync($"{Root}/{report.Id}/results?page=1&pageSize=10&versionNumber=2");
        await probe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        using var revoked = await Share(owner, report.Id, p.Relationship.Id, false); await Status(revoked, 200);
        probe.Release.TrySetResult(); using var response = await read; await Status(response, 200);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(); Assert.Equal(1, json.GetProperty("totalCount").GetInt32()); Assert.Single(json.GetProperty("items").EnumerateArray());
        using var next = await expert.GetAsync($"{Root}/{report.Id}/results?page=1&pageSize=10&versionNumber=2"); await Status(next, 403);
    }

    [PostgresFact]
    public async Task FinalApplicationRechecksCurrentExpertVerification()
    {
        var fake = new ExtractionFake { Pause = true }; await using var f = await AnalysisHost(fake); var p = await Seed(f);
        using var owner = Bearer(f, p.Owner, "client"); using var expert = Bearer(f, p.Expert, "dietitian");
        var report = await Upload(owner); await Authorize(f, p, owner, report); await Start(expert, report.Id, 1);
        var work = Process(f); await fake.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await using var db = f.Database(); await db.DietitianProfiles.Where(x => x.Id == p.Dietitian.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsVerified, false));
        fake.Release.TrySetResult(); await work;
        Assert.Equal("cancelled", (await db.LabProcessingJobs.SingleAsync()).Status); Assert.Empty(await db.LabResults.ToArrayAsync()); Assert.Single(await db.LabReportVersions.ToArrayAsync());
    }

    private sealed class ResultReadProbe : DbCommandInterceptor
    {
        internal bool Armed;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Armed && command.CommandText.Contains("lab_results") && command.CommandText.Contains("count(*)"))
            { Armed = false; Entered.TrySetResult(); await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken); }
            return result;
        }
    }
}
