using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SmartNutrition.Api.Features.FoodItems;

internal static class UsdaCatalogSource
{
    internal const string ResourceName = "SmartNutrition.UsdaCatalog.json";
    // Approved M8 snapshot, stored with LF line endings. A changed release must be
    // reviewed explicitly; never derive this expected digest from the input file.
    internal const string ContentSha256 = "1bd111b01e93fa3b8433abbfc2c15230bb0e0557863cd61377aac421e779a3cc";
    private static readonly Dictionary<string, (string Version, string Hash)> Releases = new()
    {
        ["Foundation"] = ("2026-10-29", "dd414cc9f1a132626bad354ef6655972c78b44aff14f16114dc899708663c579"),
        ["SR Legacy"] = ("2018-04", "b80817294b8850530aaedf2e515c02593b1824f763a0ff356e5c2081643e6fd0")
    };
    private static readonly (string Key, int[] Ids, string Unit)[] Nutrients =
    [
        ("energyKcal", [2048, 2047, 1008], "kcal"), ("proteinGrams", [1003], "g"),
        ("carbsGrams", [1005], "g"), ("fatGrams", [1004], "g")
    ];

    internal static IReadOnlyList<FoodItem> ReadBundled()
    {
        using var stream = typeof(UsdaCatalogSource).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new FoodCatalogImportException();
        return ReadVerified(stream);
    }

    internal static IReadOnlyList<FoodItem> ReadVerified(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        var content = copy.ToArray();
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(content), Convert.FromHexString(ContentSha256)))
            throw new FoodCatalogImportException();
        using var document = JsonDocument.Parse(content);
        return Read(document.RootElement);
    }

    internal static IReadOnlyList<FoodItem> Read(JsonElement root)
    {
        try
        {
            if (Text(root, "previewFormat") != "usda-tr-preview-2") throw new FoodCatalogImportException();
            var source = root.GetProperty("source");
            var license = Text(source, "license"); var licenseUrl = Text(source, "licenseUrl");
            if (Text(source, "provider") != "USDA FoodData Central" || license != "CC0 1.0 Universal" ||
                licenseUrl != "https://creativecommons.org/publicdomain/zero/1.0/") throw new FoodCatalogImportException();
            var rows = root.GetProperty("foods").EnumerateArray().Select(food => ReadFood(food, license, licenseUrl)).ToArray();
            if (rows.Length != 397 || rows.Select(x => x.SourceFoodId).Distinct(StringComparer.Ordinal).Count() != rows.Length)
                throw new FoodCatalogImportException();
            return rows;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        { throw new FoodCatalogImportException(); }
    }

    private static FoodItem ReadFood(JsonElement food, string license, string licenseUrl)
    {
        var basis = food.GetProperty("basis");
        if (Number(basis.GetProperty("amount")) != 100 || Text(basis, "unit") != "g" ||
            !basis.GetProperty("ediblePortion").GetBoolean()) throw new FoodCatalogImportException();
        var id = food.GetProperty("fdcId").GetInt64();
        if (id <= 0) throw new FoodCatalogImportException();
        var source = food.GetProperty("source"); var type = Text(source, "dataType");
        if (!Releases.TryGetValue(type, out var release) || Text(source, "releaseDate") != release.Version ||
            Text(source, "archiveSha256") != release.Hash || Text(source, "provider") != "USDA FoodData Central")
            throw new FoodCatalogImportException();
        var sourceUrl = Text(source, "url");
        if (sourceUrl != $"https://fdc.nal.usda.gov/food-details/{id}/nutrients") throw new FoodCatalogImportException();
        var aliases = food.GetProperty("aliasesTr").EnumerateArray().Select(x => ValidText(x.GetString())).ToArray();
        if (aliases.Length > 100) throw new FoodCatalogImportException();
        var name = Text(food, "nameTr"); var original = Text(food, "originalName");
        var preparation = Text(food, "preparationTr");
        var normalizedName = FoodItemText.Normalize(name);
        if (normalizedName.Length == 0) throw new FoodCatalogImportException();
        food.TryGetProperty("nutrientMapping", out var sourceMapping);
        food.TryGetProperty("per100g", out var per100g);
        var mapping = sourceMapping.ValueKind == JsonValueKind.Object
            ? JsonNode.Parse(sourceMapping.GetRawText())!.AsObject() : new JsonObject();
        var values = new List<decimal?>();
        foreach (var (key, ids, unit) in Nutrients)
        {
            var value = NumberProperty(per100g, key);
            if (sourceMapping.ValueKind != JsonValueKind.Object || !sourceMapping.TryGetProperty(key, out var metadata) || metadata.ValueKind == JsonValueKind.Null)
            { mapping[key] = null; values.Add(null); continue; }
            if (metadata.ValueKind != JsonValueKind.Object)
            {
                mapping[key] = new JsonObject { ["quality"] = "invalidSourceValue", ["sourceAmount"] = null };
                values.Add(null); continue;
            }
            var sourceValue = metadata.TryGetProperty("sourceAmount", out var amount) ? Number(amount) : null;
            var correctNutrient = metadata.TryGetProperty("nutrientId", out var nutrientId) && nutrientId.ValueKind == JsonValueKind.Number &&
                nutrientId.TryGetInt32(out var number) && ids.Contains(number) &&
                metadata.TryGetProperty("unit", out var actualUnit) && actualUnit.ValueKind == JsonValueKind.String && actualUnit.GetString() == unit;
            var quality = sourceValue < 0 ? "negativeSourceValue" :
                correctNutrient && sourceValue is >= 0 && value == sourceValue ? "usable" : "invalidSourceValue";
            mapping[key]!["quality"] = quality;
            values.Add(quality == "usable" ? value : null);
        }
        var sourceRecord = food.GetRawText();
        var hashInput = JsonSerializer.Serialize(new { food, license, licenseUrl });
        var row = new FoodItem
        {
            Name = name, OriginalName = original, Aliases = aliases, Preparation = FoodItemText.Preparation(preparation),
            PreparationDescription = preparation, CaloriesKcal = values[0], ProteinGrams = values[1],
            CarbsGrams = values[2], FatGrams = values[3], SourceFoodId = id.ToString(CultureInfo.InvariantCulture),
            SourceDataType = type, SourceVersion = release.Version, SourceUrl = sourceUrl, SourceArchiveSha256 = release.Hash,
            License = license, LicenseUrl = licenseUrl, NutrientMappingJson = mapping.ToJsonString(),
            SourceRecordJson = sourceRecord, SourceRecordSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput))).ToLowerInvariant(),
            NormalizedName = normalizedName,
            SearchText = FoodItemText.Normalize(string.Join(' ', new[] { name, original, preparation }.Concat(aliases)))
        };
        foreach (var portion in food.GetProperty("portions").EnumerateArray())
        {
            var amount = NumberProperty(portion, "sourceAmount"); var grams = NumberProperty(portion, "gramWeight");
            if (amount is not > 0 || grams is not > 0 || !portion.TryGetProperty("source", out var proof) ||
                proof.ValueKind != JsonValueKind.Object || !proof.TryGetProperty("foodPortion", out var originalPortion) ||
                NumberProperty(originalPortion, "amount") != amount || NumberProperty(originalPortion, "gramWeight") != grams ||
                !proof.TryGetProperty("fdcId", out var sourceId) || sourceId.ValueKind != JsonValueKind.Number ||
                !sourceId.TryGetInt64(out var sourceFoodId) || sourceFoodId != id ||
                TextProperty(proof, "provider") != "USDA FoodData Central" || TextProperty(proof, "releaseDate") != release.Version)
                continue; // Unverified measures remain only in the original source record, never as usable portions.
            var portionId = TextProperty(portion, "id"); var label = TextProperty(portion, "labelTr");
            if (portionId is null || label is null || !originalPortion.TryGetProperty("id", out var originalId) || originalId.ToString() != portionId)
                continue;
            if (row.Portions.Any(x => x.SourcePortionId == portionId))
                throw new FoodCatalogImportException();
            row.Portions.Add(new FoodItemPortion { FoodItemId = row.Id, SourcePortionId = portionId,
                Label = label, SourceAmount = amount.Value, GramWeight = grams.Value,
                SourcePortionJson = proof.GetRawText() });
        }
        return row;
    }

    private static decimal? Number(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number) ? number : null;
    private static decimal? NumberProperty(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var number) ? Number(number) : null;
    private static string? TextProperty(JsonElement value, string key)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out var field) || field.ValueKind != JsonValueKind.String) return null;
        var text = field.GetString();
        return !string.IsNullOrWhiteSpace(text) && text.Length <= 2000 && !text.Contains('\0') ? text : null;
    }
    private static string Text(JsonElement element, string key) => ValidText(element.GetProperty(key).GetString());
    private static string ValidText(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 2000 && !value.Contains('\0')
        ? value : throw new FoodCatalogImportException();
}

internal sealed class FoodCatalogImportException : Exception
{
    internal FoodCatalogImportException() : base("The USDA catalogue could not be imported; check the bundled source and migration state.") { }
}
