using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SmartNutrition.Api.Features.FoodItems;

// The project's own food database: ingredients with per-100 g values and dishes computed from
// standard recipes. Each record carries an id and a version; a changed record needs a new version.
internal static partial class ProjectFoodCatalog
{
    internal const string ResourceName = "SmartNutrition.ProjectFoods.json";
    internal const string DataSource = "project";
    internal const string License = "Smart Nutrition proje verisi";

    // Icon categories shared with the web food icons (apps/web/src/features/nutritionPlans/foodCategories.ts).
    internal static readonly IReadOnlySet<string> Categories = new HashSet<string>(StringComparer.Ordinal)
    {
        "bread", "grains", "pasta", "flour", "oats", "tubers", "poultry", "red-meat", "fish", "seafood", "eggs",
        "cheese", "yogurt", "milk", "cream", "legumes", "vegetables", "leafy-greens", "mushrooms", "fresh-fruit",
        "dried-fruit", "oils", "nuts", "seeds", "spreads", "olives", "hot-drinks", "cold-drinks", "plant-drinks",
        "smoothies", "protein-drinks", "water", "sauces", "pickles", "spices", "sweet-products",
        "soups", "stews", "pastries"
    };

    internal static readonly IReadOnlyDictionary<string, string> PreparationLabels = new Dictionary<string, string>
    {
        ["raw"] = "Pişmeden önce", ["cooked"] = "Pişmiş", ["ready"] = "Hazır tüketilen"
    };

    private static readonly string[] NutrientKeys = ["caloriesKcal", "proteinGrams", "carbsGrams", "fatGrams"];
    private static readonly HashSet<string> CommonKeys = ["id", "version", "kind", "name", "aliases", "preparation", "category", "portions"];

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex Slug();

    internal static IReadOnlyList<FoodItem> ReadBundled()
    {
        using var stream = typeof(ProjectFoodCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new FoodCatalogImportException("Gömülü besin veritabanı dosyası bulunamadı.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return Read(copy.ToArray());
    }

    internal static IReadOnlyList<FoodItem> Read(byte[] content)
    {
        var archive = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        JsonNode? root;
        try { root = JsonNode.Parse(content); }
        catch (JsonException) { throw new FoodCatalogImportException("Besin veritabanı dosyası geçerli JSON değil."); }
        if (root is not JsonObject document || Keys(document, "format", "foods") is false ||
            Str(document["format"]) != "smart-nutrition-foods-1" || document["foods"] is not JsonArray foods)
            throw new FoodCatalogImportException("Besin veritabanı dosyasının biçimi tanınmadı.");

        var records = foods.Select(x => x as JsonObject ?? throw new FoodCatalogImportException("Her kayıt bir nesne olmalı.")).ToArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            var id = Id(record);
            if (!ids.Add(id)) throw Error(id, "aynı kimlik birden fazla kez kullanılmış");
            foreach (var name in NamesOf(record, id))
                if (!names.TryAdd(name, id) && names[name] != id)
                    throw Error(id, $"'{name}' adı veya eş adı '{names[name]}' kaydında da kullanılıyor");
        }
        var ingredients = records.Where(x => Str(x["kind"]) == "ingredient")
            .ToDictionary(x => (string)x["id"]!, x => (Record: x, Values: IngredientValues(x)), StringComparer.Ordinal);
        return records.Select(record => Row(record, archive, ingredients)).ToArray();
    }

    private static FoodItem Row(JsonObject record, string archive, Dictionary<string, (JsonObject Record, decimal?[] Values)> ingredients)
    {
        var id = (string)record["id"]!;
        var kind = Str(record["kind"]);
        decimal?[] values; JsonObject mapping;
        if (kind == "ingredient")
        {
            if (!Keys(record, [.. CommonKeys, "per100g"])) throw Error(id, "malzeme yalnız per100g değerleri içerir");
            values = ingredients[id].Values;
            mapping = new JsonObject { ["method"] = "direct" };
        }
        else if (kind == "dish")
        {
            if (!Keys(record, [.. CommonKeys, "recipe"])) throw Error(id, "yemek yalnız recipe (tarif) içerir");
            (values, mapping) = Recipe(record, id, ingredients);
        }
        else throw Error(id, "kind 'ingredient' veya 'dish' olmalı");

        var name = Text(record["name"], id, "name", 200);
        var aliases = Aliases(record, id);
        var preparation = Str(record["preparation"]) is { } value && PreparationLabels.ContainsKey(value)
            ? value : throw Error(id, "preparation 'raw', 'cooked' veya 'ready' olmalı");
        var category = Str(record["category"]) is { } group && Categories.Contains(group)
            ? group : throw Error(id, "category tanımlı ikon kategorilerinden biri olmalı");
        var version = record["version"] is JsonValue number && number.TryGetValue<int>(out var parsed) && parsed >= 1
            ? parsed : throw Error(id, "version 1 veya daha büyük bir tam sayı olmalı");
        var canonical = record.ToJsonString();
        var digestInput = new JsonObject { ["record"] = JsonNode.Parse(canonical), ["per100g"] = Values(values) }.ToJsonString();
        var row = new FoodItem
        {
            Name = name, OriginalName = name, Aliases = aliases, Preparation = preparation,
            PreparationDescription = PreparationLabels[preparation], CaloriesKcal = values[0], ProteinGrams = values[1],
            CarbsGrams = values[2], FatGrams = values[3], DataSource = DataSource, SourceFoodId = id, SourceDataType = kind,
            SourceVersion = version.ToString(CultureInfo.InvariantCulture), SourceUrl = "", SourceArchiveSha256 = archive,
            License = License, LicenseUrl = "", NutrientMappingJson = mapping.ToJsonString(), SourceRecordJson = canonical,
            SourceRecordSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(digestInput))).ToLowerInvariant(),
            NormalizedName = FoodItemText.Normalize(name), Category = category, IsActive = true,
            SearchText = FoodItemText.Normalize(string.Join(' ', aliases.Prepend(name).Append(PreparationLabels[preparation])))
        };
        if (record["portions"] is not JsonArray portions || portions.Count > 50) throw Error(id, "portions en fazla 50 öğelik bir liste olmalı");
        foreach (var item in portions)
        {
            if (item is not JsonObject portion || !Keys(portion, "id", "label", "grams")) throw Error(id, "porsiyon id, label ve grams içermeli");
            var portionId = Str(portion["id"]) is { } slug && Slug().IsMatch(slug) ? slug : throw Error(id, "porsiyon kimliği geçersiz");
            var grams = Number(portion["grams"]) is > 0 and <= 5000 and var g ? g : throw Error(id, $"'{portionId}' porsiyonunun gramı 0-5000 arasında olmalı");
            if (row.Portions.Any(x => x.SourcePortionId == portionId)) throw Error(id, $"'{portionId}' porsiyonu tekrarlanmış");
            row.Portions.Add(new FoodItemPortion
            {
                FoodItemId = row.Id, SourcePortionId = portionId, Label = Text(portion["label"], id, "porsiyon etiketi", 200),
                SourceAmount = 1, GramWeight = grams, SourcePortionJson = portion.ToJsonString()
            });
        }
        return row;
    }

    private static (decimal?[] Values, JsonObject Mapping) Recipe(JsonObject record, string id,
        Dictionary<string, (JsonObject Record, decimal?[] Values)> ingredients)
    {
        if (record["recipe"] is not JsonObject recipe || !Keys(recipe, "ingredients", "totalWeightGrams") ||
            recipe["ingredients"] is not JsonArray parts || parts.Count is 0 or > 50)
            throw Error(id, "recipe 1-50 malzeme ve totalWeightGrams içermeli");
        var total = Number(recipe["totalWeightGrams"]) is > 0 and <= 100000 and var t ? t : throw Error(id, "totalWeightGrams pozitif olmalı");
        var sums = new decimal?[] { 0, 0, 0, 0 }; var weight = 0m;
        var used = new JsonArray(); var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in parts)
        {
            if (item is not JsonObject part || !Keys(part, "id", "grams")) throw Error(id, "tarif malzemesi id ve grams içermeli");
            var partId = Str(part["id"]) ?? "";
            if (!ingredients.TryGetValue(partId, out var ingredient)) throw Error(id, $"tarifteki '{partId}' bir malzeme kaydı değil");
            if (!seen.Add(partId)) throw Error(id, $"tarifte '{partId}' tekrarlanmış");
            var grams = Number(part["grams"]) is > 0 and <= 100000 and var g ? g : throw Error(id, $"'{partId}' gramı pozitif olmalı");
            weight += grams;
            for (var i = 0; i < sums.Length; i++) sums[i] = sums[i] + ingredient.Values[i] * grams / 100m;
            used.Add(new JsonObject { ["id"] = partId, ["version"] = ingredient.Record["version"]!.DeepClone(), ["grams"] = grams });
        }
        if (Str(record["preparation"]) is "raw" or "ready" && weight != total)
            throw Error(id, $"pişmeden önce/hazır yemekte totalWeightGrams malzeme toplamına ({weight} g) eşit olmalı");
        var values = sums.Select(x => x is null ? null : (decimal?)Math.Round(x.Value / total * 100m, 2, MidpointRounding.AwayFromZero)).ToArray();
        // A mistyped cooked weight must not produce an impossible dish.
        if (!Realistic(values)) throw Error(id, "tariften hesaplanan 100 g değerleri gerçekçi değil; totalWeightGrams'ı kontrol edin");
        return (values, new JsonObject { ["method"] = "recipe", ["ingredients"] = used, ["totalWeightGrams"] = total });
    }

    private static decimal?[] IngredientValues(JsonObject record)
    {
        var id = (string)record["id"]!;
        if (record["per100g"] is not JsonObject values || !Keys(values, NutrientKeys)) throw Error(id, "per100g dört besin değerini içermeli");
        var result = NutrientKeys.Select<string, decimal?>(key => values[key] is null ? null
            : Number(values[key]) is >= 0 and var n ? n : throw Error(id, $"{key} sıfır veya pozitif olmalı")).ToArray();
        if (!Realistic(result)) throw Error(id, "100 g için değerler gerçekçi değil");
        return result;
    }

    private static bool Realistic(decimal?[] values) => !(values[0] > 900) && values.Skip(1).Sum(x => x ?? 0) <= 100;

    private static IEnumerable<string> NamesOf(JsonObject record, string id) =>
        Aliases(record, id).Prepend(Text(record["name"], id, "name", 200)).Select(FoodItemText.Normalize).Distinct(StringComparer.Ordinal);

    private static string[] Aliases(JsonObject record, string id) =>
        record["aliases"] is JsonArray aliases && aliases.Count <= 100
            ? aliases.Select(x => Text(x, id, "eş ad", 200)).ToArray()
            : throw Error(id, "aliases en fazla 100 öğelik bir liste olmalı");

    private static string Id(JsonObject record) =>
        (string?)(record["id"] as JsonValue) is { Length: <= 80 } id && Slug().IsMatch(id)
            ? id : throw new FoodCatalogImportException("Kayıt kimliği küçük harf, rakam ve tire içermeli: " + record["id"]?.ToJsonString());

    private static string Text(JsonNode? node, string id, string field, int max) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) &&
        text.Length <= max && text == text.Trim() && FoodItemText.Normalize(text).Length > 0
            ? text : throw Error(id, $"{field} boş olmayan, baş/son boşluksuz bir metin olmalı");

    private static string? Str(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static decimal? Number(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<decimal>(out var number) ? number : null;

    private static bool Keys(JsonObject value, params string[] keys) =>
        value.Count == keys.Length && keys.All(value.ContainsKey);

    private static JsonArray Values(decimal?[] values) => new(values.Select(x => x is null ? null : JsonValue.Create(x.Value)).ToArray());

    private static FoodCatalogImportException Error(string id, string reason) => new($"'{id}': {reason}.");
}
