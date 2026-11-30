using System.Globalization;
using System.Text;
using System.Text.Json;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.FoodItems;

public sealed record FoodItemPortionResponse(string SourcePortionId, string Label, decimal SourceAmount, decimal GramWeight);
public sealed record FoodItemResponse(Guid Id, string Name, string OriginalName, IReadOnlyList<string> Aliases,
    string Preparation, string PreparationDescription, decimal ServingBasisGrams, decimal? CaloriesKcal,
    decimal? ProteinGrams, decimal? CarbsGrams, decimal? FatGrams, string DataSource, string SourceFoodId,
    string SourceDataType, string SourceVersion, string SourceUrl, string SourceArchiveSha256,
    string License, string LicenseUrl, IReadOnlyList<FoodItemPortionResponse> Portions, JsonElement NutrientMapping)
{
    internal static FoodItemResponse From(FoodItem row) => new(row.Id, row.Name, row.OriginalName, row.Aliases.ToArray(),
        row.Preparation, row.PreparationDescription, row.ServingBasisGrams, row.CaloriesKcal, row.ProteinGrams,
        row.CarbsGrams, row.FatGrams, row.DataSource, row.SourceFoodId, row.SourceDataType, row.SourceVersion,
        row.SourceUrl, row.SourceArchiveSha256, row.License, row.LicenseUrl,
        row.Portions.OrderBy(x => x.SourcePortionId, StringComparer.Ordinal)
            .Select(x => new FoodItemPortionResponse(x.SourcePortionId, x.Label, x.SourceAmount, x.GramWeight)).ToArray(),
        JsonSerializer.Deserialize<JsonElement>(row.NutrientMappingJson));
}

internal sealed record FoodItemQuery(int Page, int PageSize, string[] Terms, string? Preparation)
{
    internal static FoodItemQuery Read(HttpRequest request)
    {
        if (request.Query.Any(x => x.Value.Count != 1 || x.Key is not ("page" or "pageSize" or "q" or "preparation")))
            throw new ResourceOperationException(400);
        if (!int.TryParse(request.Query["page"], NumberStyles.None, CultureInfo.InvariantCulture, out var page) || page < 1 ||
            !int.TryParse(request.Query["pageSize"], NumberStyles.None, CultureInfo.InvariantCulture, out var size) || size is < 1 or > 100 ||
            ((long)page - 1) * size > int.MaxValue) throw new ResourceOperationException(400);
        var terms = Array.Empty<string>();
        if (request.Query.TryGetValue("q", out var value))
        {
            if (value[0] is null || value[0]!.Length > 200 || value[0]!.Contains('\0')) throw new ResourceOperationException(400);
            terms = FoodItemText.Normalize(value[0]!).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (terms.Length == 0) throw new ResourceOperationException(400);
        }
        string? preparation = null;
        if (request.Query.TryGetValue("preparation", out var filter))
        {
            preparation = filter[0];
            if (preparation is not ("raw" or "cooked" or "unknown")) throw new ResourceOperationException(400);
        }
        return new(page, size, terms.Distinct(StringComparer.Ordinal).ToArray(), preparation);
    }
}

internal static class FoodItemText
{
    internal static string Normalize(string value)
    {
        var text = new StringBuilder(); var separator = false;
        foreach (var c in value.Replace('ı', 'i').Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c))
            {
                if (separator && text.Length > 0) text.Append(' ');
                text.Append(char.ToLowerInvariant(c)); separator = false;
            }
            else separator = true;
        }
        return text.ToString().Normalize(NormalizationForm.FormC);
    }

    internal static string Preparation(string description)
    {
        var value = Normalize(description);
        if (value.StartsWith("cig", StringComparison.Ordinal) || value == "kuru pismemis") return "raw";
        // Drying, canning or an unspecified preparation does not establish raw/cooked status.
        if (new[] { "haslanmis", "az suda pismis", "kuru isiyla pismis", "nemli isiyla pismis",
            "firinda pismis", "tavada pismis", "tavada ust izgara", "ust izgarada", "pose", "demlenmis",
            "pismis hazirlanmis", "kavrulmus", "kizartilmis", "izgara", "on kizartma", "kati haslanmis" }
            .Any(prefix => value.StartsWith(prefix, StringComparison.Ordinal))) return "cooked";
        return "unknown";
    }
}
