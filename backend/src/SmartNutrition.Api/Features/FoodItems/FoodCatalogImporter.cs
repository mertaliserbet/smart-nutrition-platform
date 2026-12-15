using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartNutrition.Api.Data;

namespace SmartNutrition.Api.Features.FoodItems;

public sealed record FoodCatalogImportResult(int FoodsRead, int Created, int Unchanged, int Retired, int PortionsCreated, int NullNutrientValues);

public sealed class FoodCatalogImporter(AppDbContext database)
{
    public Task<FoodCatalogImportResult> ImportAsync(CancellationToken token = default) =>
        ImportAsync(ProjectFoodCatalog.ReadBundled(), token);

    internal async Task<FoodCatalogImportResult> ImportAsync(IReadOnlyList<FoodItem> rows, CancellationToken token = default)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        // Serialize imports in this schema, including simultaneous CLI processes. The unique index
        // is a second line of defence. Transaction rollback never leaves a half-imported catalogue.
        await database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtextextended(current_schema() || ':food-catalog:project', 0))", token);
        var existing = await database.Set<FoodItem>().Where(x => x.DataSource == ProjectFoodCatalog.DataSource).ToListAsync(token);
        var versions = existing.ToLookup(x => x.SourceFoodId, StringComparer.Ordinal);
        var added = new List<FoodItem>(); var restored = new List<FoodItem>(); var unchanged = 0;
        foreach (var row in rows)
        {
            var version = Version(row);
            var prior = versions[row.SourceFoodId].ToArray();
            var latest = prior.Length == 0 ? 0 : prior.Max(Version);
            if (version < latest)
                throw new FoodCatalogImportException($"'{row.SourceFoodId}': dosyadaki sürüm {version}, veritabanındaki sürüm {latest}; sürüm geri alınamaz.");
            if (version == latest)
            {
                // A changed record under an unchanged version must get a new version, so meals that
                // already use the old values never change silently.
                var same = prior.Single(x => Version(x) == version);
                if (same.SourceRecordSha256 != row.SourceRecordSha256)
                    throw new FoodCatalogImportException($"'{row.SourceFoodId}': kayıt veya hesaplanan değerleri değişmiş; sürümünü {version + 1} yapın.");
                if (!same.IsActive) restored.Add(same); // a record put back into the file
                unchanged++; continue;
            }
            added.Add(row);
        }
        var current = rows.ToDictionary(x => x.SourceFoodId, Version, StringComparer.Ordinal);
        var retired = 0;
        foreach (var row in existing.Where(x => x.IsActive))
        {
            // A record removed from the file is retired; an older version is superseded by its new one.
            if (!current.TryGetValue(row.SourceFoodId, out var version)) { row.IsActive = false; retired++; }
            else if (version > Version(row)) row.IsActive = false;
        }
        // Retire first: the active-record index admits one active version per record.
        await database.SaveChangesAsync(token);
        foreach (var row in restored) row.IsActive = true;
        database.Set<FoodItem>().AddRange(added);
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new(rows.Count, added.Count, unchanged, retired, added.Sum(x => x.Portions.Count),
            rows.Sum(x => new[] { x.CaloriesKcal, x.ProteinGrams, x.CarbsGrams, x.FatGrams }.Count(v => v is null)));
    }

    private static int Version(FoodItem row) => int.Parse(row.SourceVersion, NumberStyles.None, CultureInfo.InvariantCulture);
}

internal static class FoodCatalogImportCommand
{
    internal static async Task<int> RunAsync()
    {
        try
        {
            var builder = WebApplication.CreateBuilder(Array.Empty<string>());
            var configured = builder.Configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(configured)) throw new FoodCatalogImportException("Veritabanı bağlantısı yapılandırılmamış.");
            var connection = new NpgsqlConnectionStringBuilder(configured) { IncludeErrorDetail = false };
            await using var database = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connection.ConnectionString, options => options.MigrationsHistoryTable("__ef_migrations_history"))
                .EnableSensitiveDataLogging(false).Options);
            if ((await database.Database.GetPendingMigrationsAsync()).Any())
                throw new FoodCatalogImportException("Bekleyen migration var; otomatik migration uygulanmaz.");
            var result = await new FoodCatalogImporter(database).ImportAsync();
            Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (FoodCatalogImportException error)
        {
            Console.Error.WriteLine("Besin veritabanı aktarılamadı: " + error.Message);
            return 2;
        }
        catch (Exception error) when (error is NpgsqlException or InvalidOperationException or ArgumentException or DbUpdateException)
        {
            // Do not print configuration, provider diagnostics or credentials.
            Console.Error.WriteLine("Besin veritabanı aktarılamadı. Veritabanı bağlantısını ve uygulanmış migration'ları kontrol edin. Hiçbir değişiklik kaydedilmedi.");
            return 2;
        }
    }
}

// The message names the record and the rule it breaks; it never contains configuration or credentials.
internal sealed class FoodCatalogImportException(string message) : Exception(message);
