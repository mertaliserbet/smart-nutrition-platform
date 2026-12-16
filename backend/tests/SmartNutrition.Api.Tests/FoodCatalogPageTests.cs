using System.Text.Json.Nodes;
using SmartNutrition.Api.Features.FoodItems;

namespace SmartNutrition.Api.Tests;

// output/limely-besin-veritabani.html is generated from project-foods.json. This keeps every record
// added to the database visible on the page: run `python tools/food-catalog-page/build_page.py` after editing it.
public sealed class FoodCatalogPageTests
{
    [Fact]
    public void PageShowsEveryRecordOfTheFoodDatabaseWithItsCurrentValues()
    {
        var html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FoodCatalogPage", "limely-besin-veritabani.html"));
        const string start = "const DATA = ";
        var from = html.IndexOf(start, StringComparison.Ordinal) + start.Length;
        var page = JsonNode.Parse(html[from..html.IndexOf(";\n", from, StringComparison.Ordinal)])!["foods"]!.AsArray()
            .ToDictionary(x => (string)x!["id"]!, x => x!.AsObject());

        const string hint = "Sayfa güncel değil: python tools/food-catalog-page/build_page.py komutunu çalıştırın.";
        var bundled = ProjectFoodCatalog.ReadBundled();
        Assert.True(bundled.Count == page.Count, hint);
        foreach (var row in bundled)
        {
            Assert.True(page.TryGetValue(row.SourceFoodId, out var food), $"'{row.SourceFoodId}' sayfada yok. {hint}");
            var values = food["values"]!.AsArray().Select(x => x?.GetValue<decimal>()).ToArray();
            var same = (string)food["name"]! == row.Name && food["version"]!.GetValue<int>().ToString() == row.SourceVersion &&
                (string)food["kind"]! == row.SourceDataType && (string)food["preparation"]! == row.Preparation &&
                (string)food["category"]! == row.Category &&
                values.SequenceEqual([row.CaloriesKcal, row.ProteinGrams, row.CarbsGrams, row.FatGrams]);
            Assert.True(same, $"'{row.SourceFoodId}' sayfada eski değerlerle görünüyor. {hint}");
        }
    }
}
