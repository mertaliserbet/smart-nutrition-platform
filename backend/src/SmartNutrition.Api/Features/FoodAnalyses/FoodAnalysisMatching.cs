using System.Data;
using Microsoft.EntityFrameworkCore;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.FoodItems;

namespace SmartNutrition.Api.Features.FoodAnalyses;

public sealed record FoodAnalysisCandidateResponse(FoodItemResponse FoodItem, string MatchKind);
public sealed record FoodAnalysisMatchResponse(int SuggestionIndex, string DisplayName, string Preparation,
    string Status, int TotalCandidateCount, IReadOnlyList<FoodAnalysisCandidateResponse> Candidates);
public sealed record FoodAnalysisMatchesResponse(Guid FoodAnalysisId, Guid? MealLogId, IReadOnlyList<FoodAnalysisMatchResponse> Matches);
internal sealed record FoodMatchingEntry(Guid Id, string Name, string OriginalName, string[] Aliases, string Preparation);
internal sealed record FoodMatch(Guid FoodItemId, string Kind, int Rank);

public sealed class FoodAnalysisMatchingService(AppDbContext database)
{
    internal async Task<FoodAnalysisMatchesResponse> GetAsync(Guid clientId, Guid id, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var analysis = await FoodAnalysisMealService.ReadAnalysisAsync(database, clientId, id, token);
        var entries = await database.FoodItems.AsNoTracking().Where(x => x.IsActive).Select(x => new FoodMatchingEntry(x.Id, x.Name, x.OriginalName, x.Aliases, x.Preparation)).ToArrayAsync(token);
        var matches = analysis.Suggestions.Select(suggestion => Match(suggestion, entries)).ToArray();
        var ids = matches.SelectMany(x => x.Take(20)).Select(x => x.FoodItemId).Distinct().ToArray();
        var foods = await database.FoodItems.AsNoTracking().Where(x => ids.Contains(x.Id)).Include(x => x.Portions).ToDictionaryAsync(x => x.Id, token);
        var mealId = await database.MealLogs.IgnoreQueryFilters().Where(x => x.ClientId == clientId && x.FoodAnalysisId == id)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(token);
        await transaction.CommitAsync(token);
        return new(id, mealId, analysis.Suggestions.Select((suggestion, index) =>
        {
            var candidates = matches[index];
            var status = candidates.Length == 0 ? "unmatched" : candidates.Length == 1 && candidates[0].Rank <= 1 ? "exact" : "ambiguous";
            return new FoodAnalysisMatchResponse(index, suggestion.DisplayName, suggestion.Preparation, status, candidates.Length,
                candidates.Take(20).Select(x => new FoodAnalysisCandidateResponse(FoodItemResponse.From(foods[x.FoodItemId]), x.Kind)).ToArray());
        }).ToArray());
    }

    internal static FoodMatch[] Match(FoodAnalysisSuggestion suggestion, IEnumerable<FoodMatchingEntry> entries)
    {
        var primary = FoodItemText.Normalize(suggestion.DisplayName);
        var alternatives = suggestion.Alternatives.Select(x => FoodItemText.Normalize(x.DisplayName)).Where(x => x.Length > 0).ToHashSet(StringComparer.Ordinal);
        var terms = primary.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // Only the opposite state is excluded: ready-to-eat foods match any preparation.
        return entries.Where(x => !(suggestion.Preparation == "raw" && x.Preparation == "cooked" ||
                                    suggestion.Preparation == "cooked" && x.Preparation == "raw"))
            .Select(entry =>
            {
                var name = FoodItemText.Normalize(entry.Name);
                var aliases = entry.Aliases.Select(FoodItemText.Normalize).Append(FoodItemText.Normalize(entry.OriginalName)).ToArray();
                if (name == primary) return new FoodMatch(entry.Id, "name", 0);
                if (aliases.Contains(primary, StringComparer.Ordinal)) return new FoodMatch(entry.Id, "alias", 1);
                if (alternatives.Contains(name) || aliases.Any(alternatives.Contains)) return new FoodMatch(entry.Id, "alternative", 2);
                // Whole-word candidates only. Never split a composite dish into ingredient matches,
                // stem Turkish words or turn a lexical score into a nutrition equivalence claim.
                if (suggestion.Preparation != "mixed" && terms.Length > 0 &&
                    aliases.Prepend(name).Any(label => terms.All(term => label.Split(' ').Contains(term, StringComparer.Ordinal))))
                    return new FoodMatch(entry.Id, "terms", 3);
                return null;
            }).Where(x => x is not null).Cast<FoodMatch>().OrderBy(x => x.Rank).ThenBy(x => x.FoodItemId).ToArray();
    }
}
