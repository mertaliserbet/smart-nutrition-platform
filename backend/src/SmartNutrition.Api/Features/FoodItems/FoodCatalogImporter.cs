using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartNutrition.Api.Data;

namespace SmartNutrition.Api.Features.FoodItems;

public sealed record FoodCatalogImportResult(int FoodsRead, int Created, int Unchanged, int PortionsCreated, int NullNutrientValues);

public sealed class FoodCatalogImporter(AppDbContext database)
{
    public async Task<FoodCatalogImportResult> ImportAsync(CancellationToken token = default)
    {
        var rows = UsdaCatalogSource.ReadBundled();
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        // Serialize imports in this schema, including simultaneous CLI processes. The unique index
        // is a second line of defence. Transaction rollback never leaves a half-imported catalogue.
        await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtextextended(current_schema() || ':food-catalog:usda', 0))", token);
        var existing = await database.Set<FoodItem>().AsNoTracking().Where(x => x.DataSource == "usda")
            .Select(x => new { x.SourceDataType, x.SourceVersion, x.SourceFoodId, x.SourceRecordSha256 }).ToListAsync(token);
        var identities = existing.ToDictionary(x => (x.SourceDataType, x.SourceVersion, x.SourceFoodId));
        var created = 0; var portions = 0;
        foreach (var row in rows)
        {
            if (identities.TryGetValue((row.SourceDataType, row.SourceVersion, row.SourceFoodId), out var prior))
            {
                // A changed record under an unchanged source/version must be investigated, not
                // silently substituted. New approved releases get a distinct source identity.
                if (prior.SourceRecordSha256 != row.SourceRecordSha256) throw new FoodCatalogImportException();
                continue;
            }
            database.Set<FoodItem>().Add(row); created++; portions += row.Portions.Count;
        }
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new(rows.Count, created, rows.Count - created, portions,
            rows.Sum(x => new[] { x.CaloriesKcal, x.ProteinGrams, x.CarbsGrams, x.FatGrams }.Count(v => v is null)));
    }
}

internal static class FoodCatalogImportCommand
{
    internal static async Task<int> RunAsync()
    {
        try
        {
            var builder = WebApplication.CreateBuilder(Array.Empty<string>());
            var configured = builder.Configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(configured)) throw new FoodCatalogImportException();
            var connection = new NpgsqlConnectionStringBuilder(configured) { IncludeErrorDetail = false };
            await using var database = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connection.ConnectionString, options => options.MigrationsHistoryTable("__ef_migrations_history"))
                .EnableSensitiveDataLogging(false).Options);
            if ((await database.Database.GetPendingMigrationsAsync()).Any()) throw new FoodCatalogImportException();
            var result = await new FoodCatalogImporter(database).ImportAsync();
            Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception error) when (error is FoodCatalogImportException or NpgsqlException or InvalidOperationException or ArgumentException)
        {
            // Do not print configuration, source contents, provider diagnostics or credentials.
            Console.Error.WriteLine("USDA catalogue import failed. Verify the configured database, applied migrations and bundled source. No automatic migration was applied.");
            return 2;
        }
    }
}
