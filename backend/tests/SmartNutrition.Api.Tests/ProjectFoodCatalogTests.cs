using System.Text;
using System.Text.Json.Nodes;
using SmartNutrition.Api.Features.FoodItems;

namespace SmartNutrition.Api.Tests;

public sealed class ProjectFoodCatalogTests
{
    private static JsonObject Ingredient(string id, decimal? kcal = 360m, decimal? protein = 6.6m, decimal? carbs = 79.3m,
        decimal? fat = 0.6m, string name = "Pirinç", string preparation = "raw", string category = "grains") => new()
    {
        ["id"] = id, ["version"] = 1, ["kind"] = "ingredient", ["name"] = name, ["aliases"] = new JsonArray(),
        ["preparation"] = preparation, ["category"] = category,
        ["per100g"] = new JsonObject { ["caloriesKcal"] = kcal, ["proteinGrams"] = protein, ["carbsGrams"] = carbs, ["fatGrams"] = fat },
        ["portions"] = new JsonArray()
    };

    private static JsonObject Dish(string id, string name, decimal total, string preparation = "cooked", params (string Id, decimal Grams)[] parts) => new()
    {
        ["id"] = id, ["version"] = 1, ["kind"] = "dish", ["name"] = name, ["aliases"] = new JsonArray(),
        ["preparation"] = preparation, ["category"] = "grains",
        ["recipe"] = new JsonObject
        {
            ["ingredients"] = new JsonArray(parts.Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["grams"] = x.Grams }).ToArray()),
            ["totalWeightGrams"] = total
        },
        ["portions"] = new JsonArray(new JsonObject { ["id"] = "porsiyon", ["label"] = "1 porsiyon", ["grams"] = 200 })
    };

    private static IReadOnlyList<FoodItem> Read(params JsonObject[] foods) =>
        ProjectFoodCatalog.Read(Encoding.UTF8.GetBytes(new JsonObject
        {
            ["format"] = "smart-nutrition-foods-1",
            ["foods"] = new JsonArray(foods.Select(x => (JsonNode)x).ToArray())
        }.ToJsonString()));

    private static void Rejected(params JsonObject[] foods) => Assert.Throws<FoodCatalogImportException>(() => Read(foods));

    [Fact]
    public void DishValuesAreComputedPer100GramsFromItsRecipeAndTotalWeight()
    {
        var rows = Read(Ingredient("pirinc"), Ingredient("su", 0, 0, 0, 0, "Su", "ready", "water"),
            Dish("pilav", "Pirinç pilavı", 560, "cooked", ("pirinc", 200), ("su", 360)));
        var dish = rows.Single(x => x.SourceFoodId == "pilav");
        Assert.Equal(128.57m, dish.CaloriesKcal); Assert.Equal(2.36m, dish.ProteinGrams);
        Assert.Equal(28.32m, dish.CarbsGrams); Assert.Equal(0.21m, dish.FatGrams);
        Assert.Equal(("project", "dish", "1", "cooked", "Pişmiş", "grains", true),
            (dish.DataSource, dish.SourceDataType, dish.SourceVersion, dish.Preparation, dish.PreparationDescription, dish.Category, dish.IsActive));
        Assert.Equal(200m, Assert.Single(dish.Portions).GramWeight);
        var mapping = JsonNode.Parse(dish.NutrientMappingJson)!;
        Assert.Equal("recipe", (string?)mapping["method"]);
        Assert.Equal(560m, (decimal?)mapping["totalWeightGrams"]);
        Assert.Equal("pirinc", (string?)mapping["ingredients"]![0]!["id"]);
        Assert.Equal("direct", (string?)JsonNode.Parse(rows[0].NutrientMappingJson)!["method"]);
        Assert.DoesNotContain("usda", string.Join(' ', rows.Select(x => x.SourceRecordJson + x.License + x.SourceUrl)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnknownIngredientValueStaysUnknownInTheDishInsteadOfBecomingZero()
    {
        var dish = Read(Ingredient("pirinc", protein: null), Dish("pilav", "Pilav", 100, "cooked", ("pirinc", 100)))[1];
        Assert.Null(dish.ProteinGrams); Assert.Equal(360m, dish.CaloriesKcal);
    }

    [Fact]
    public void RecordDigestChangesWhenAnIngredientChangesTheComputedDishValue()
    {
        var before = Read(Ingredient("pirinc"), Dish("pilav", "Pilav", 100, "cooked", ("pirinc", 100)))[1].SourceRecordSha256;
        var after = Read(Ingredient("pirinc", kcal: 350), Dish("pilav", "Pilav", 100, "cooked", ("pirinc", 100)))[1].SourceRecordSha256;
        Assert.NotEqual(before, after);
    }

    [Fact]
    public void SearchMatchesTurkishTextWithOrWithoutTurkishCharacters()
    {
        var soup = Ingredient("corba", name: "Mercimek çorbası"); soup["aliases"] = new JsonArray("Kırmızı mercimek çorbası");
        var row = Read(soup)[0];
        Assert.Equal("mercimek corbasi", row.NormalizedName);
        Assert.Contains("kirmizi mercimek corbasi", row.SearchText);
    }

    [Fact]
    public void InvalidOrAmbiguousRecordsAreRejected()
    {
        Rejected(Ingredient("a"), Ingredient("a", name: "Başka"));                                  // duplicate id
        Rejected(Ingredient("a"), Ingredient("b"));                                                 // duplicate name
        var alias = Ingredient("b", name: "Bulgur"); alias["aliases"] = new JsonArray("pirinç");
        Rejected(Ingredient("a"), alias);                                                           // alias equals another name
        Rejected(Ingredient("a", category: "not-a-category"));
        Rejected(Ingredient("a", preparation: "unknown"));
        Rejected(Ingredient("a", kcal: -1));
        Rejected(Ingredient("a", protein: 60, carbs: 60));                                          // macros over 100 g
        Rejected(Ingredient("a"), Dish("d", "Yemek", 100, "cooked", ("yok", 100)));                 // unknown ingredient
        Rejected(Ingredient("a"), Dish("d", "Yemek", 100, "cooked", ("a", 100)), Dish("e", "Yemek 2", 100, "cooked", ("d", 100))); // dish in dish
        Rejected(Ingredient("a"), Dish("d", "Yemek", 150, "raw", ("a", 100)));                      // raw weight must equal sum
        Rejected(Ingredient("a"), Dish("d", "Yemek", 100, "cooked"));                               // empty recipe
        var extra = Ingredient("a"); extra["source"] = "x"; Rejected(extra);                         // unknown field
        var badId = Ingredient("A B"); Rejected(badId);
        Rejected(Ingredient("a"), Dish("d", "Yemek", 10, "cooked", ("a", 100)));                   // cooked weight typo: 3600 kcal/100 g
        foreach (var field in new[] { "kind", "preparation", "category" })
        {
            var wrongType = Ingredient("a"); wrongType[field] = 1; Rejected(wrongType);              // wrong JSON type is a record error
        }
    }

    [Fact]
    public void BundledCatalogIsValidAndContainsTurkishDishesWithoutUsdaReferences()
    {
        var rows = ProjectFoodCatalog.ReadBundled();
        Assert.Contains(rows, x => x.SourceDataType == "dish" && x.NormalizedName == "mercimek corbasi");
        Assert.Contains(rows, x => x.SourceDataType == "dish" && x.NormalizedName == "pirinc pilavi");
        Assert.All(rows, x => Assert.DoesNotContain("usda", x.SourceRecordJson, StringComparison.OrdinalIgnoreCase));
        Assert.All(rows.Where(x => x.SourceDataType == "dish"), x => Assert.NotNull(x.CaloriesKcal));
    }
}
