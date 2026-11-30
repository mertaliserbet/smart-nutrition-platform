using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace SmartNutrition.Api.Features.FoodAnalyses;

public sealed class FoodAnalysisOptions
{
    public const string SectionName = "FoodAnalysis";
    // Explicit opt-in: adding an API key alone must never open external image processing.
    public bool Enabled { get; set; }
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "gemini-3.5-flash-lite";
    public int TimeoutSeconds { get; set; } = 30;
    public int UserRequestsPerMinute { get; set; } = 1;
    public int UserRequestsPerDay { get; set; } = 10;
    public int ProjectRequestsPerMinute { get; set; } = 2;
    public int ProjectRequestsPerDay { get; set; } = 20;

    internal bool IsValid() => Regex.IsMatch(Model, "^gemini-[a-z0-9.-]{1,80}$", RegexOptions.CultureInvariant) &&
        TimeoutSeconds is >= 1 and <= 30 && UserRequestsPerMinute is >= 1 and <= 100 &&
        UserRequestsPerDay is >= 1 and <= 10000 && ProjectRequestsPerMinute is >= 1 and <= 1000 &&
        ProjectRequestsPerDay is >= 1 and <= 100000 && (!Enabled ||
        (!string.IsNullOrWhiteSpace(ApiKey) && ApiKey.Length <= 256 && !ApiKey.Any(char.IsWhiteSpace)));
}

internal static class FoodAnalysisRegistration
{
    internal static IServiceCollection AddFoodAnalyses(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<FoodAnalysisOptions>().Bind(configuration.GetSection(FoodAnalysisOptions.SectionName))
            .Validate(x => x.IsValid(), "Food analysis configuration is invalid.").ValidateOnStart();
        services.AddHttpClient<GeminiFoodAnalysisClient>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        services.AddSingleton<FoodImageNormalizer>();
        services.AddSingleton<FoodAnalysisUploadCapacity>();
        services.AddSingleton<FoodAnalysisQueue>();
        services.AddScoped<FoodAnalysisService>();
        services.AddHostedService<FoodAnalysisWorker>();
        return services;
    }
}

internal sealed class FoodAnalysisFailure(string code, int? providerStatusCode = null) : Exception("Food analysis failed.")
{
    internal string Code { get; } = code;
    internal int? ProviderStatusCode { get; } = providerStatusCode;
}
