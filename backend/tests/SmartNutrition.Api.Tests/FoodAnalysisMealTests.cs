using SmartNutrition.Api.Features.FoodAnalyses;
using SmartNutrition.Api.Features.FoodItems;
using SmartNutrition.Api.Features.MealLogs;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Tests;

public sealed class FoodAnalysisMealTests
{
    internal static FoodAnalysisSuggestion Suggestion(string name = "Yoğurt", string preparation = "unknown", string[]? components = null) =>
        new(name, 0.8m, null, null, "not_estimable", "", preparation, [], ["Miktar bilinmiyor."], components ?? []);
    internal static FoodAnalysisResult Analysis(params FoodAnalysisSuggestion[] suggestions) =>
        new("food", "usable", suggestions.Length == 0 ? [Suggestion()] : suggestions, ["Kullanıcı incelemesi gerekir."], true);
    internal static FoodItem Food(decimal? calories = 10.123456789m) => new()
    {
        Id = Guid.NewGuid(), Name = "Yoğurt", OriginalName = "Yogurt", Aliases = ["sade yoğurt"],
        Preparation = "unknown", CaloriesKcal = calories, ProteinGrams = 2, CarbsGrams = null, FatGrams = 0,
        Portions = [new FoodItemPortion { SourcePortionId = "portion-1", Label = "source measure", SourceAmount = 2, GramWeight = 75 }]
    };
    internal static MealLogItemRequest Item(Guid? id = null, decimal? grams = 25, string name = "Yoğurt", int? suggestion = 0) =>
        new() { DisplayName = name, FoodItemId = id, QuantityGrams = grams, SuggestionIndex = suggestion, IsEstimated = false };

    [Fact]
    public void TurkishNormalizationAliasesAndPreparationReturnAllCandidatesWithoutForcingOne()
    {
        var raw = new FoodMatchingEntry(Guid.NewGuid(), "Pirinç, çiğ", "Rice raw", ["PİRİNÇ"], "raw");
        var cooked = new FoodMatchingEntry(Guid.NewGuid(), "Pirinç, pişmiş", "Rice cooked", ["pirinç"], "cooked");
        var cooked2 = new FoodMatchingEntry(Guid.NewGuid(), "Esmer pirinç, pişmiş", "Brown rice", ["haşlanmış kahverengi pirinç"], "cooked");
        var unknown = FoodAnalysisMatchingService.Match(Suggestion("PİRİNÇ"), [raw, cooked, cooked2]);
        Assert.Equal(3, unknown.Length);
        var onlyRaw = FoodAnalysisMatchingService.Match(Suggestion("pirinc", "raw"), [raw, cooked, cooked2]);
        Assert.Equal(raw.Id, Assert.Single(onlyRaw).FoodItemId);
        var onlyCooked = FoodAnalysisMatchingService.Match(Suggestion("PİRİNÇ", "cooked"), [raw, cooked, cooked2]);
        Assert.Equal(2, onlyCooked.Length); Assert.DoesNotContain(onlyCooked, x => x.FoodItemId == raw.Id);
        var ready = new FoodMatchingEntry(Guid.NewGuid(), "Pirinç patlağı", "Pirinç patlağı", ["pirinç"], "ready");
        Assert.Contains(FoodAnalysisMatchingService.Match(Suggestion("pirinç", "cooked"), [raw, ready]), x => x.FoodItemId == ready.Id);
        Assert.Contains(FoodAnalysisMatchingService.Match(Suggestion("pirinç", "raw"), [cooked, ready]), x => x.FoodItemId == ready.Id);
    }

    [Fact]
    public void ExactNamesAndModelAlternativesKeepTheirDifferentReasons()
    {
        var first = new FoodMatchingEntry(Guid.NewGuid(), "Yoğurt", "Yogurt", [], "unknown");
        var second = new FoodMatchingEntry(Guid.NewGuid(), "Süzme yoğurt", "Greek yogurt", [], "unknown");
        var input = Suggestion() with { Alternatives = [new("Süzme yoğurt", "Türü belirsiz.")] };
        var result = FoodAnalysisMatchingService.Match(input, [second, first]);
        Assert.Equal("name", result[0].Kind); Assert.Equal("alternative", result[1].Kind);
    }

    [Fact]
    public void CompositeMealsAreNotReconstructedFromIngredientCatalogueRecords()
    {
        var ingredients = new[] { new FoodMatchingEntry(Guid.NewGuid(), "Yumurta", "Egg", [], "cooked"),
            new FoodMatchingEntry(Guid.NewGuid(), "Domates", "Tomato", [], "raw") };
        Assert.Empty(FoodAnalysisMatchingService.Match(Suggestion("Menemen", "mixed"), ingredients));
        Assert.Empty(FoodAnalysisMatchingService.Match(Suggestion("Patates ve havuç", "mixed"), ingredients));
    }

    [Fact]
    public void DecimalCalculationPreservesPrecisionUnknownValuesAndRealZero()
    {
        var food = Food(); var result = FoodAnalysisMealService.Resolve(Analysis(), [Item(food.Id)], new Dictionary<Guid, FoodItem> { [food.Id] = food });
        var item = Assert.Single(result);
        Assert.Equal(2.53086419725m, item.CaloriesKcal); Assert.Equal(0.5m, item.ProteinGrams);
        Assert.Null(item.CarbsGrams); Assert.Equal(0m, item.FatGrams); Assert.True(item.IsEstimated);
        var summary = FoodAnalysisMealService.Summary(result);
        Assert.Equal(2.53086419725m, summary.CaloriesKcal.KnownTotal); Assert.Equal(1, summary.CarbsGrams.MissingItemCount);
        Assert.Equal(0m, summary.CarbsGrams.KnownTotal); Assert.Equal(0, summary.MealLogCount);
    }

    [Fact]
    public void SourcePortionAmountIsRelativeToItsOwnSourceAmount()
    {
        var food = Food(10); var item = new MealLogItemRequest { DisplayName="Yoğurt", IsEstimated=false, FoodItemId=food.Id,
            SourcePortionId="portion-1", PortionAmount=3 };
        var result = Assert.Single(FoodAnalysisMealService.Resolve(Analysis(), [item], new Dictionary<Guid, FoodItem> { [food.Id] = food }));
        Assert.Equal(112.5m, result.QuantityGrams); Assert.Equal(11.25m, result.CaloriesKcal); Assert.Equal(2.25m, result.ProteinGrams);
    }

    [Theory][InlineData(true)][InlineData(false)]
    public void UnknownQuantityOrUnmatchedFoodNeverProducesNutrition(bool hasCatalogue)
    {
        var food = Food(); var item = Item(hasCatalogue ? food.Id : null, hasCatalogue ? null : 50);
        var result = Assert.Single(FoodAnalysisMealService.Resolve(Analysis(), [item], new Dictionary<Guid, FoodItem> { [food.Id] = food }));
        Assert.Null(result.CaloriesKcal); Assert.Null(result.ProteinGrams); Assert.Null(result.CarbsGrams); Assert.Null(result.FatGrams);
    }

    [Theory][InlineData("zero")][InlineData("negative")][InlineData("both")][InlineData("portion_missing")]
    [InlineData("portion_foreign")][InlineData("portion_negative")][InlineData("missing_food")][InlineData("macro")]
    [InlineData("suggestion")][InlineData("recipe")][InlineData("overflow")]
    public void InvalidQuantitiesReferencesAndClientMacrosFailBeforeAnyPersistence(string scenario)
    {
        var food = Food();
        var input = scenario switch
        {
            "zero" => Item(food.Id, 0), "negative" => Item(food.Id, -1),
            "both" => new MealLogItemRequest { DisplayName="Yoğurt",IsEstimated=true,FoodItemId=food.Id,QuantityGrams=20,SourcePortionId="portion-1",PortionAmount=1 },
            "portion_missing" => new MealLogItemRequest { DisplayName="Yoğurt",IsEstimated=true,FoodItemId=food.Id,PortionAmount=1 },
            "portion_foreign" => new MealLogItemRequest { DisplayName="Yoğurt",IsEstimated=true,FoodItemId=food.Id,SourcePortionId="other",PortionAmount=1 },
            "portion_negative" => new MealLogItemRequest { DisplayName="Yoğurt",IsEstimated=true,FoodItemId=food.Id,SourcePortionId="portion-1",PortionAmount=-1 },
            "missing_food" => Item(Guid.NewGuid()),
            "macro" => new MealLogItemRequest { DisplayName="Yoğurt",IsEstimated=true,FoodItemId=food.Id,CaloriesKcal=999 },
            "suggestion" => Item(food.Id, suggestion:2),
            "recipe" => new MealLogItemRequest { DisplayName="Yoğurt",IsEstimated=true,RecipeId=Guid.NewGuid() },
            _ => Item(food.Id, decimal.MaxValue)
        };
        var error = Assert.Throws<ResourceOperationException>(() => FoodAnalysisMealService.Resolve(Analysis(), [input], new Dictionary<Guid, FoodItem> { [food.Id] = food }));
        Assert.Equal(422,error.StatusCode);
    }

    [Theory][InlineData("name")][InlineData("food")][InlineData("component")][InlineData("component_alias")]
    public void DuplicateAndWholeDishComponentSelectionsAreRejected(string mode)
    {
        var food = Food(); var egg = Food(); egg.Id = Guid.NewGuid(); egg.Name = "Yumurta, bütün"; egg.Aliases = ["Yumurta"];
        var first = Item(food.Id,name:"Menemen");
        var second = mode switch
        {
            "name" => Item(null,name:"MENEMEN",suggestion:null),
            "food" => Item(food.Id,name:"Diğer ad",suggestion:null),
            "component" => Item(null,name:"Yumurta",suggestion:0),
            _ => Item(egg.Id,name:"Kullanıcının değiştirdiği ad",suggestion:null)
        };
        var result = Analysis(Suggestion("Menemen", "mixed", ["Yumurta"]));
        var error = Assert.Throws<ResourceOperationException>(() => FoodAnalysisMealService.Resolve(result,[first,second],new Dictionary<Guid,FoodItem> { [food.Id]=food,[egg.Id]=egg }));
        Assert.Equal("food_components_overlap",error.Code);
    }

    [Fact]
    public void OneMixedSuggestionCanBeReplacedWithSeparateCatalogueIngredients()
    {
        var rice = Food(); rice.Name = "Pirinç"; rice.Aliases = ["haşlanmış pirinç"];
        var chicken = Food(); chicken.Name = "Tavuk"; chicken.Aliases = ["pişmiş tavuk"];
        var analysis = Analysis(Suggestion("Tavuklu pilav", "mixed", ["Pirinç", "Tavuk"]));
        var selected = FoodAnalysisMealService.Resolve(analysis,
            [Item(rice.Id, 120, "Pirinç", 0), Item(chicken.Id, 80, "Tavuk", 0)],
            new Dictionary<Guid, FoodItem> { [rice.Id] = rice, [chicken.Id] = chicken });
        Assert.Equal(2, selected.Length); Assert.All(selected, x => Assert.Equal(0, x.SuggestionIndex));
        var retainedWhole = Item(null, 200, "Tavuklu pilav", null);
        var error = Assert.Throws<ResourceOperationException>(() => FoodAnalysisMealService.Resolve(analysis,
            [retainedWhole, Item(rice.Id, 120, "Pirinç", 0)], new Dictionary<Guid, FoodItem> { [rice.Id] = rice }));
        Assert.Equal("food_components_overlap", error.Code);
    }

    [Fact]
    public void UserCanRemoveRenameAndAddWithoutBeingForcedToKeepAModelSuggestion()
    {
        var food = Food(); var result = FoodAnalysisMealService.Resolve(Analysis(Suggestion("Menemen","mixed")),
            [Item(food.Id,name:"Düzeltilmiş yoğurt",suggestion:null),Item(null,grams:null,name:"Elle eklenen yemek",suggestion:null)],new Dictionary<Guid,FoodItem> { [food.Id]=food });
        Assert.Equal(2,result.Length); Assert.Equal("Düzeltilmiş yoğurt",result[0].DisplayName); Assert.Null(result[1].CaloriesKcal);
        Assert.Equal(1,FoodAnalysisMealService.Summary(result).CaloriesKcal.MissingItemCount);
    }
}
