using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;

namespace SmartNutrition.Api.Tests;

// A synthetic row in the retired USDA catalogue shape, written with only the columns that exist
// before the project food database migration, for tests that start from an older schema.
internal static class LegacyFoodRow
{
    internal static async Task<Guid> InsertAsync(AppDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($$"""
            INSERT INTO food_items (id, name, original_name, aliases, preparation, preparation_description, serving_basis_grams,
                calories_kcal, data_source, source_food_id, source_data_type, source_version, source_url, source_archive_sha256,
                license, license_url, nutrient_mapping, source_record, source_record_sha256, normalized_name, search_text)
            VALUES ({{id}}, 'Sentetik eski kayıt', 'Synthetic', ARRAY[]::text[], 'unknown', 'Belirtilmemiş', 100, 50, 'usda', {{id.ToString("N")}}, 'SR Legacy',
                '2018-04', 'https://example.test', {{new string('a', 64)}}, 'synthetic', 'https://example.test', '{}'::jsonb, '{}'::jsonb,
                {{new string('b', 64)}}, 'sentetik eski kayit', 'sentetik eski kayit')
            """);
        return id;
    }
}
