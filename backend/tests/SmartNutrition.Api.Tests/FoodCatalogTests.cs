using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using SmartNutrition.Api.Data.Migrations;
using SmartNutrition.Api.Features.FoodItems;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Tests;

public sealed class FoodCatalogTests
{
    [Fact]
    public void FrozenCatalogMatchesItsPinAndKeepsAllM81RecordDigests()
    {
        using var stream = typeof(FoodItem).Assembly.GetManifestResourceStream(UsdaCatalogSource.ResourceName)!;
        Assert.Equal(UsdaCatalogSource.ContentSha256, Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant());
        var rows = UsdaCatalogSource.ReadBundled();
        var fingerprints = string.Join('\n', rows.OrderBy(x => x.SourceFoodId, StringComparer.Ordinal)
            .Select(x => $"{x.SourceDataType}|{x.SourceVersion}|{x.SourceFoodId}|{x.SourceRecordSha256}"));
        // Captured from the M8.1 resource before relocation; includes every source
        // identity and record digest, independent of the snapshot's file line endings.
        Assert.Equal("5df63ceb99ad7f9426c79511a325660b25c6a5d443b0df102ed13f41c3236639",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprints))).ToLowerInvariant());
    }

    [Theory]
    [InlineData("nutrients")]
    [InlineData("truncated")]
    [InlineData("whitespace")]
    public void ChangedCatalogBytesAreRejectedBeforeParsingOrImport(string mutation)
    {
        byte[] content;
        if (mutation == "nutrients")
        {
            var node = Source(); var food = node["foods"]![0]!;
            var changed = food["per100g"]!["energyKcal"]!.GetValue<decimal>() + 1;
            food["per100g"]!["energyKcal"] = changed;
            food["nutrientMapping"]!["energyKcal"]!["sourceAmount"] = changed;
            // The source's declared archive hash is unchanged and the JSON remains
            // structurally valid. Only the separately pinned content digest rejects it.
            Assert.Equal(397, UsdaCatalogSource.Read(JsonSerializer.SerializeToElement(node)).Count);
            content = Encoding.UTF8.GetBytes(node.ToJsonString());
        }
        else
        {
            using var stream = typeof(FoodItem).Assembly.GetManifestResourceStream(UsdaCatalogSource.ResourceName)!;
            using var copy = new MemoryStream(); stream.CopyTo(copy); var original = copy.ToArray();
            content = mutation == "truncated" ? original[..(original.Length / 2)] : [.. original, (byte)' '];
        }
        using var altered = new MemoryStream(content);
        Assert.Throws<FoodCatalogImportException>(() => UsdaCatalogSource.ReadVerified(altered));
    }

    [Fact]
    public void BundledSourcePreservesEveryRecordReleaseAliasPortionAndUnknownValue()
    {
        var rows = UsdaCatalogSource.ReadBundled();
        Assert.Equal(397, rows.Count); Assert.Equal(277, rows.Count(x => x.SourceDataType == "Foundation"));
        Assert.Equal(120, rows.Count(x => x.SourceDataType == "SR Legacy"));
        Assert.Equal(281, rows.Sum(x => x.Portions.Count)); Assert.Equal(157, rows.Count(x => x.Portions.Count != 0));
        Assert.All(rows, x => { Assert.Equal(100m, x.ServingBasisGrams); Assert.NotEmpty(x.Aliases); Assert.Equal("CC0 1.0 Universal", x.License); });
        Assert.Equal(27, rows.Count(x => x.CaloriesKcal is null)); Assert.Equal(16, rows.Count(x => x.ProteinGrams is null));
        Assert.Equal(33, rows.Count(x => x.CarbsGrams is null)); Assert.Equal(25, rows.Count(x => x.FatGrams is null));
        var negative = rows.Where(x => JsonSerializer.Deserialize<JsonElement>(x.NutrientMappingJson)
            .GetProperty("carbsGrams").ValueKind == JsonValueKind.Object && JsonSerializer.Deserialize<JsonElement>(x.NutrientMappingJson)
            .GetProperty("carbsGrams").GetProperty("quality").GetString() == "negativeSourceValue").ToArray();
        Assert.Equal(6, negative.Length);
        Assert.All(negative, x => { Assert.Null(x.CarbsGrams); Assert.True(JsonSerializer.Deserialize<JsonElement>(x.NutrientMappingJson).GetProperty("carbsGrams").GetProperty("sourceAmount").GetDecimal() < 0); });
        Assert.Contains(rows, x => x.FatGrams == 0); Assert.Contains(rows, x => x.Preparation == "raw"); Assert.Contains(rows, x => x.Preparation == "cooked");
        var again = UsdaCatalogSource.ReadBundled(); Assert.Equal(rows.Select(x => x.SourceRecordSha256), again.Select(x => x.SourceRecordSha256));
    }

    [Theory]
    [InlineData("ÇİĞ SÜT", "cig sut")]
    [InlineData("I İ ı i", "i i i i")]
    [InlineData("şöğüş, yeşil-biber", "sogus yesil biber")]
    public void SearchNormalizesTurkishWithoutWildcardOperators(string input, string expected) => Assert.Equal(expected, FoodItemText.Normalize(input));

    [Theory]
    [InlineData("Çiğ · dondurulmuş", "raw")]
    [InlineData("Kuru · pişmemiş", "raw")]
    [InlineData("Haşlanmış · süzülmüş", "cooked")]
    [InlineData("Fırında pişmiş", "cooked")]
    [InlineData("Konserve", "unknown")]
    [InlineData("Kurutulmuş", "unknown")]
    [InlineData("Kaynakta pişirme belirtilmemiş", "unknown")]
    public void PreparationNeverInfersCookingFromUnspecifiedOrPreservedFoods(string input, string expected) => Assert.Equal(expected, FoodItemText.Preparation(input));

    [Theory]
    [InlineData("-1")]
    [InlineData("null")]
    [InlineData("\"NaN\"")]
    [InlineData("1e100")]
    public void InvalidNutrientValueRemainsNullWithoutInventingReplacement(string invalid)
    {
        var node = Source(); node["foods"]![0]!["per100g"]!["energyKcal"] = JsonNode.Parse(invalid);
        var row = UsdaCatalogSource.Read(JsonSerializer.SerializeToElement(node))[0];
        Assert.Null(row.CaloriesKcal); Assert.Contains("invalidSourceValue", row.NutrientMappingJson);
    }

    [Fact]
    public void WrongNutrientUnitCannotBecomeAUsableMacro()
    {
        var node = Source(); node["foods"]![0]!["nutrientMapping"]!["proteinGrams"]!["unit"] = "mg";
        Assert.Null(UsdaCatalogSource.Read(JsonSerializer.SerializeToElement(node))[0].ProteinGrams);
    }

    [Fact]
    public void AbsentNutrientFieldsAndMalformedMetadataRemainNull()
    {
        var node = Source(); var food = node["foods"]![0]!;
        food["per100g"]!.AsObject().Remove("energyKcal");
        food["nutrientMapping"]!.AsObject().Remove("proteinGrams");
        food["nutrientMapping"]!["carbsGrams"] = "invalid metadata";
        var row = UsdaCatalogSource.Read(JsonSerializer.SerializeToElement(node))[0];
        Assert.Null(row.CaloriesKcal); Assert.Null(row.ProteinGrams); Assert.Null(row.CarbsGrams);
    }

    [Theory]
    [InlineData("sourceAmount", null)]
    [InlineData("sourceAmount", "null")]
    [InlineData("sourceAmount", "-5")]
    [InlineData("sourceAmount", "0")]
    [InlineData("sourceAmount", "\"invalid\"")]
    [InlineData("sourceAmount", "true")]
    [InlineData("sourceAmount", "[]")]
    [InlineData("sourceAmount", "1e100")]
    [InlineData("gramWeight", null)]
    [InlineData("gramWeight", "null")]
    [InlineData("gramWeight", "-5")]
    [InlineData("gramWeight", "0")]
    [InlineData("gramWeight", "\"invalid\"")]
    [InlineData("gramWeight", "true")]
    [InlineData("gramWeight", "{}")]
    [InlineData("gramWeight", "1e100")]
    [InlineData("source", "null")]
    [InlineData("source/foodPortion", "[]")]
    [InlineData("source/foodPortion/amount", null)]
    [InlineData("source/foodPortion/gramWeight", null)]
    [InlineData("source/fdcId", "\"invalid\"")]
    [InlineData("source/provider", null)]
    [InlineData("id", null)]
    [InlineData("labelTr", null)]
    public void InvalidOrUnverifiedPortionIsSkippedWithoutLosingItsOriginalSource(string path, string? invalid)
    {
        var node = Source(); var food = node["foods"]!.AsArray().First(x => x!["portions"]!.AsArray().Count > 0)!;
        var sourceFoodId = food["fdcId"]!.ToString(); var portion = food["portions"]![0]!;
        var parts = path.Split('/'); var parent = portion;
        foreach (var part in parts[..^1]) parent = parent[part]!;
        if (invalid is null) parent.AsObject().Remove(parts[^1]);
        else parent[parts[^1]] = JsonNode.Parse(invalid);
        var rows = UsdaCatalogSource.Read(JsonSerializer.SerializeToElement(node));
        Assert.Equal(397, rows.Count); Assert.Equal(280, rows.Sum(x => x.Portions.Count));
        var imported = rows.Single(x => x.SourceFoodId == sourceFoodId);
        Assert.True(JsonNode.DeepEquals(food, JsonNode.Parse(imported.SourceRecordJson)));
    }

    [Fact]
    public void WrongBasisOrDuplicateSourceOrChangedArchiveFailsClosed()
    {
        var basis = Source(); basis["foods"]![0]!["basis"]!["amount"] = 1;
        Assert.Throws<FoodCatalogImportException>(() => UsdaCatalogSource.Read(JsonSerializer.SerializeToElement(basis)));
        var duplicate = Source(); duplicate["foods"]![1] = duplicate["foods"]![0]!.DeepClone();
        Assert.Throws<FoodCatalogImportException>(() => UsdaCatalogSource.Read(JsonSerializer.SerializeToElement(duplicate)));
        var archive = Source(); archive["foods"]![0]!["source"]!["archiveSha256"] = new string('0', 64);
        Assert.Throws<FoodCatalogImportException>(() => UsdaCatalogSource.Read(JsonSerializer.SerializeToElement(archive)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?page=1")]
    [InlineData("?page=0&pageSize=20")]
    [InlineData("?page=1&pageSize=101")]
    [InlineData("?page=2147483647&pageSize=100")]
    [InlineData("?page=1&page=2&pageSize=20")]
    [InlineData("?page=1&pageSize=20&q=")]
    [InlineData("?page=1&pageSize=20&q=%25")]
    [InlineData("?page=1&pageSize=20&preparation=boiled")]
    [InlineData("?page=1&pageSize=20&clientId=other")]
    public void QueryRejectsUnknownDuplicateEmptyAndUnboundedInputs(string input)
    {
        var request = new DefaultHttpContext().Request; request.QueryString = new QueryString(input);
        Assert.Throws<ResourceOperationException>(() => FoodItemQuery.Read(request));
    }

    [Fact]
    public void MigrationOnlyAddsCatalogTablesAndGuardsNonemptyRollback()
    {
        var migration = new AddFoodCatalog();
        Assert.Equal(new[] { "food_item_portions", "food_items" }, migration.UpOperations.OfType<CreateTableOperation>().Select(x => x.Name).Order().ToArray());
        Assert.All(migration.UpOperations, x => Assert.True(x is CreateTableOperation or CreateIndexOperation));
        var rollback = Assert.IsType<SqlOperation>(migration.DownOperations[0]).Sql;
        Assert.Contains("LOCK TABLE food_items, food_item_portions IN ACCESS EXCLUSIVE MODE;", rollback);
        Assert.True(rollback.IndexOf("LOCK TABLE", StringComparison.Ordinal) < rollback.IndexOf("IF EXISTS", StringComparison.Ordinal));
    }

    private static JsonNode Source()
    {
        using var stream = typeof(FoodItem).Assembly.GetManifestResourceStream(UsdaCatalogSource.ResourceName)!;
        return JsonNode.Parse(stream)!;
    }
}
