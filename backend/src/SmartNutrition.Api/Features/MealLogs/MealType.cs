using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmartNutrition.Api.Features.MealLogs;

[JsonConverter(typeof(MealTypeJsonConverter))]
public enum MealType
{
    // Declaration order is the display order (comparison API, editors); values are stored by name.
    Breakfast,
    Lunch,
    Snack,
    AfternoonSnack,
    Dinner,
    LateSnack,
    Other
}

internal sealed class MealTypeJsonConverter : JsonStringEnumConverter<MealType>
{
    public MealTypeJsonConverter() : base(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) { }
}
