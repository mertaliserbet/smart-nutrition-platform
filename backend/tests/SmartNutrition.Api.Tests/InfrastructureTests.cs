using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;

namespace SmartNutrition.Api.Tests;

public sealed class InfrastructureTests
{
    [Theory]
    [InlineData("Auth:Jwt:Issuer")]
    [InlineData("Auth:Jwt:Audience")]
    [InlineData("Auth:Jwt:SigningKeyBase64")]
    public async Task MissingJwtConfigurationFailsClosedBeforeServingRequests(string missingSetting)
    {
        await using var factory = new ApiFactory(missingJwtSetting: missingSetting);
        Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
    }

    [Theory]
    [InlineData("verify-email", "token")]
    [InlineData("resend-verification", "email")]
    [InlineData("login", "email")]
    public async Task OversizedVerificationRequestsReturnShared413OnRealKestrel(string route, string field)
    {
        // TestServer does not enforce Kestrel's request-size feature.
        await using var factory = new ApiFactory();
        factory.UseKestrel(0);
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/v1/auth/" + route,
            new Dictionary<string, string> { [field] = new('A', 5000) });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("payload_too_large", body.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("requestId").GetString()));
    }

    [Fact]
    public async Task Liveness_DoesNotRequireDatabaseConfiguration()
    {
        await using var factory = new ApiFactory();
        using var client = CreateClient(factory);
        using var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Readiness_IsUnavailableWhenDatabaseIsNotConfigured()
    {
        await using var factory = new ApiFactory();
        using var client = CreateClient(factory);
        using var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Unhealthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Readiness_IsUnavailableWhenPostgresCannotBeReached()
    {
        // Synthetic loopback target; no real credentials or health data.
        const string connection = "Host=127.0.0.1;Port=1;Database=synthetic_test;Timeout=1;CommandTimeout=1";
        await using var factory = new ApiFactory(connectionString: connection);
        using var client = CreateClient(factory);
        using var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Unhealthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Context_UsesPostgresWithApprovedAuthExpertAndAuditModelsAndIdentityPasswordHasher()
    {
        await using var factory = new ApiFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", database.Database.ProviderName);
        Assert.Equal([typeof(AuthSession).FullName!, typeof(ClientProfile).FullName!, typeof(RefreshToken).FullName!, typeof(User).FullName!,
            typeof(SmartNutrition.Api.Features.BodyMeasurements.BodyMeasurement).FullName!,
            typeof(SmartNutrition.Api.Features.ClientTasks.ClientTask).FullName!, typeof(SmartNutrition.Api.Features.ClientTasks.ClientTaskVersion).FullName!,
            typeof(SmartNutrition.Api.Features.Dietitians.AuditEvent).FullName!, typeof(SmartNutrition.Api.Features.Dietitians.DietitianApplicationRejection).FullName!,
            typeof(SmartNutrition.Api.Features.Dietitians.DietitianProfile).FullName!,
            typeof(SmartNutrition.Api.Features.FoodAnalyses.FoodAnalysis).FullName!,
            typeof(SmartNutrition.Api.Features.FoodItems.FoodItem).FullName!, typeof(SmartNutrition.Api.Features.FoodItems.FoodItemPortion).FullName!,
            typeof(SmartNutrition.Api.Features.HealthData.ActivityLog).FullName!, typeof(SmartNutrition.Api.Features.HealthData.HealthMetricSample).FullName!,
            typeof(SmartNutrition.Api.Features.HealthData.WearableConnection).FullName!, typeof(SmartNutrition.Api.Features.HealthData.WearableRecord).FullName!,
            typeof(SmartNutrition.Api.Features.HealthData.WearableSyncBatch).FullName!,
            typeof(SmartNutrition.Api.Features.LabReports.ConsentRecord).FullName!,
            typeof(SmartNutrition.Api.Features.LabReports.LabInsight).FullName!,
            typeof(SmartNutrition.Api.Features.LabReports.LabProcessingJob).FullName!,
            typeof(SmartNutrition.Api.Features.LabReports.LabReport).FullName!,
            typeof(SmartNutrition.Api.Features.LabReports.LabReportDocument).FullName!,
            typeof(SmartNutrition.Api.Features.LabReports.LabReportShare).FullName!,
            typeof(SmartNutrition.Api.Features.LabReports.LabReportVerification).FullName!,
            typeof(SmartNutrition.Api.Features.LabReports.LabReportVersion).FullName!,
            typeof(SmartNutrition.Api.Features.LabReports.LabResult).FullName!,
            typeof(SmartNutrition.Api.Features.MealLogs.MealLog).FullName!, typeof(SmartNutrition.Api.Features.MealLogs.MealLogComment).FullName!, typeof(SmartNutrition.Api.Features.MealLogs.MealLogItem).FullName!,
            typeof(SmartNutrition.Api.Features.NutritionPlans.NutritionPlan).FullName!, typeof(SmartNutrition.Api.Features.NutritionPlans.NutritionPlanTemplate).FullName!,
            typeof(SmartNutrition.Api.Features.NutritionPlans.NutritionPlanVersion).FullName!,
            typeof(SmartNutrition.Api.Features.PersonalNutritionTargets.PersonalNutritionTarget).FullName!,
            typeof(SmartNutrition.Api.Features.Relationships.DataSharingPermission).FullName!, typeof(SmartNutrition.Api.Features.Relationships.DietitianClientRelationship).FullName!,
            typeof(SmartNutrition.Api.Features.WaterLogs.WaterLog).FullName!],
            database.Model.GetEntityTypes().Select(entity => entity.Name).Order().ToArray());
        Assert.Collection(database.Database.GetMigrations(),
            migration => Assert.EndsWith("_AddAuthFoundation", migration),
            migration => Assert.EndsWith("_EnforceCaseInsensitiveEmails", migration),
            migration => Assert.EndsWith("_AddUserEmailVerificationState", migration),
            migration => Assert.EndsWith("_AddEmailVerificationTokens", migration),
            migration => Assert.EndsWith("_AddWebAuthSessions", migration),
            migration => Assert.EndsWith("_AddDietitianApplicationsAndAdminMfa", migration),
            migration => Assert.EndsWith("_AddRelationshipsAndSharingPermissions", migration),
            migration => Assert.EndsWith("_AddNutritionPlansAndVersions", migration),
            migration => Assert.EndsWith("_AddRefreshTokens", migration),
            migration => Assert.EndsWith("_AddPasswordReset", migration),
            migration => Assert.EndsWith("_AddMealLogSharingCategory", migration),
            migration => Assert.EndsWith("_AddMealLogs", migration),
            migration => Assert.EndsWith("_AddWaterLogs", migration),
            migration => Assert.EndsWith("_AddPersonalNutritionTargets", migration),
            migration => Assert.EndsWith("_AddBodyMeasurements", migration),
            migration => Assert.EndsWith("_AddBodyMeasurementSharingCategory", migration),
            migration => Assert.EndsWith("_AddMealLogComments", migration),
            migration => Assert.EndsWith("_AddClientTasks", migration),
            migration => Assert.EndsWith("_AddHealthDataSync", migration),
            migration => Assert.EndsWith("_AddWaterLogSharingCategory", migration),
            migration => Assert.EndsWith("_AddLabDocumentSecurity", migration),
            migration => Assert.EndsWith("_AddFoodCatalog", migration),
            migration => Assert.EndsWith("_AddFoodAnalyses", migration),
            migration => Assert.EndsWith("_AddFoodAnalysisMealConfirmation", migration),
            migration => Assert.EndsWith("_AddLabAnalysisProcessing", migration),
            migration => Assert.EndsWith("_AddNutritionPlanFoodLinksAndMacroTargets", migration),
            migration => Assert.EndsWith("_AddDietitianApplicationRejections", migration),
            migration => Assert.EndsWith("_AddAfternoonAndLateSnackMealTypes", migration),
            migration => Assert.EndsWith("_AddNutritionPlanTemplates", migration),
            migration => Assert.EndsWith("_ReplaceUsdaCatalogWithProjectFoods", migration));
        Assert.IsType<PasswordHasher<User>>(scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>());
        Assert.IsType<UpperInvariantLookupNormalizer>(scope.ServiceProvider.GetRequiredService<ILookupNormalizer>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<UserRegistrationService>());
    }

    [PostgresFact]
    [Trait("Category", "PostgreSQL")]
    public async Task ConfiguredPostgres_CanExecuteQueryAndPassReadiness()
    {
        var connection = Environment.GetEnvironmentVariable(PostgresFactAttribute.ConnectionVariable);
        await using var factory = new ApiFactory(connectionString: connection);
        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Assert.True(await database.Database.CanConnectAsync());
        await database.Database.OpenConnectionAsync();
        await using (var command = database.Database.GetDbConnection().CreateCommand())
        {
            command.CommandText = "SELECT 1";
            command.CommandTimeout = 5;
            Assert.Equal(1, await command.ExecuteScalarAsync());
        }
        await database.Database.CloseConnectionAsync();

        using var client = CreateClient(factory);
        using var response = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task OpenApiAndSwagger_AreAvailableInDevelopment()
    {
        await using var factory = new ApiFactory("Development");
        using var client = CreateClient(factory);
        using var response = await client.GetAsync("/openapi/v1.json");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("3.", document.RootElement.GetProperty("openapi").GetString());
        var paths = document.RootElement.GetProperty("paths");
        Assert.Equal(new[] { "/api/v1/admin/dietitians", "/api/v1/admin/dietitians/{dietitianId}/reject", "/api/v1/admin/dietitians/{dietitianId}/verify",
            "/api/v1/auth/admin-email-code", "/api/v1/auth/admin-web-session", "/api/v1/auth/csrf", "/api/v1/auth/login", "/api/v1/auth/logout", "/api/v1/auth/me", "/api/v1/auth/password-reset-requests", "/api/v1/auth/refresh",
            "/api/v1/auth/register", "/api/v1/auth/resend-verification", "/api/v1/auth/reset-password", "/api/v1/auth/verify-email", "/api/v1/auth/web-session",
            "/api/v1/dietitians", "/api/v1/dietitians/apply", "/api/v1/dietitians/me", "/api/v1/dietitians/me/application", "/api/v1/dietitians/me/invitation-code",
            "/api/v1/food-analyses", "/api/v1/food-analyses/{analysisId}",
            "/api/v1/food-analyses/{analysisId}/matches", "/api/v1/food-analyses/{analysisId}/meal-preview",
            "/api/v1/food-items", "/api/v1/food-items/{foodItemId}",
            "/api/v1/dietitian-relationships", "/api/v1/dietitian-relationships/{relationshipId}/accept", "/api/v1/dietitian-relationships/{relationshipId}/reject", "/api/v1/dietitian-relationships/{relationshipId}/end",
            "/api/v1/data-sharing-permissions", "/api/v1/data-sharing-permissions/{dataSharingPermissionId}", "/api/v1/dietitian/clients", "/api/v1/dietitian/clients/{clientId}/dashboard",
            "/api/v1/client-tasks", "/api/v1/client-tasks/{clientTaskId}", "/api/v1/client-tasks/{clientTaskId}/versions",
            "/api/v1/consent-records", "/api/v1/consent-records/{consentRecordId}/withdraw", "/api/v1/consent-records/policy",
            "/api/v1/lab-reports", "/api/v1/lab-reports/{id}", "/api/v1/lab-reports/{id}/document", "/api/v1/lab-reports/{id}/sharing",
            "/api/v1/lab-reports/{id}/analyses", "/api/v1/lab-reports/{id}/analyses/{analysisId}", "/api/v1/lab-reports/{id}/results",
            "/api/v1/lab-reports/{id}/versions", "/api/v1/lab-reports/{id}/versions/{versionId}",
            "/api/v1/lab-reports/{id}/verifications", "/api/v1/lab-reports/{id}/insights",
            "/api/v1/dietitian/clients/{clientId}/lab-reports", "/api/v1/dietitian/clients/{clientId}/lab-reports/result-history",
            "/api/v1/meal-logs", "/api/v1/meal-logs/{mealLogId}", "/api/v1/meal-logs/{mealLogId}/comments", "/api/v1/dietitian/clients/{clientId}/meal-logs", "/api/v1/dietitian/meal-review-queue", "/api/v1/dietitian/overview", "/api/v1/nutrition-plan-templates", "/api/v1/nutrition-plan-templates/{templateId}",
            "/api/v1/personal-nutrition-targets", "/api/v1/body-measurements", "/api/v1/body-measurements/{bodyMeasurementId}", "/api/v1/dietitian/clients/{clientId}/body-measurements",
            "/api/v1/water-logs", "/api/v1/water-logs/{waterLogId}", "/api/v1/water-logs/daily-total",
            "/api/v1/dietitian/clients/{clientId}/water-logs", "/api/v1/dietitian/clients/{clientId}/water-logs/daily-total", "/api/v1/dietitian/clients/{clientId}/water-logs/daily-history",
            "/api/v1/activity-logs", "/api/v1/activity-logs/{activityLogId}", "/api/v1/activity-logs/daily-summary", "/api/v1/health-metric-samples",
            "/api/v1/wearable-connections", "/api/v1/wearable-connections/{wearableConnectionId}", "/api/v1/wearable-connections/sync",
            "/api/v1/wearable-connections/{wearableConnectionId}/records", "/api/v1/wearable-connections/{wearableConnectionId}/records/{wearableRecordId}",
            "/api/v1/nutrition-plans", "/api/v1/nutrition-plans/active", "/api/v1/nutrition-plans/{nutritionPlanId}", "/api/v1/nutrition-plans/{nutritionPlanId}/activate", "/api/v1/nutrition-plans/{nutritionPlanId}/archive",
            "/api/v1/nutrition-plans/{nutritionPlanId}/versions", "/api/v1/nutrition-plans/{nutritionPlanId}/versions/{versionId}",
            "/api/v1/nutrition-plans/{nutritionPlanId}/versions/{versionId}/meal-comparison" }.Order(),
            paths.EnumerateObject().Select(path => path.Name).Order());
        Assert.True(paths.GetProperty("/api/v1/auth/csrf").TryGetProperty("get", out _));
        var webSession = paths.GetProperty("/api/v1/auth/web-session");
        Assert.True(webSession.TryGetProperty("post", out _));
        Assert.True(webSession.TryGetProperty("delete", out _));
        var currentUser = paths.GetProperty("/api/v1/auth/me").GetProperty("get");
        Assert.False(currentUser.TryGetProperty("requestBody", out _));
        var currentUserSchema = currentUser.GetProperty("responses").GetProperty("200").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema");
        if (currentUserSchema.TryGetProperty("$ref", out var currentUserReference))
            currentUserSchema = document.RootElement.GetProperty("components").GetProperty("schemas")
                .GetProperty(currentUserReference.GetString()!.Split('/').Last());
        Assert.Equal(["displayName", "email", "id", "isEmailVerified", "role"],
            currentUserSchema.GetProperty("properties").EnumerateObject().Select(field => field.Name).Order().ToArray());
        var login = paths.GetProperty("/api/v1/auth/login").GetProperty("post");
        var loginSchema = login.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        if (loginSchema.TryGetProperty("$ref", out var loginReference))
            loginSchema = document.RootElement.GetProperty("components").GetProperty("schemas")
                .GetProperty(loginReference.GetString()!.Split('/').Last());
        Assert.Equal(["email", "password"], loginSchema.GetProperty("properties").EnumerateObject().Select(field => field.Name).Order().ToArray());
        Assert.Equal(["email", "password"], loginSchema.GetProperty("required").EnumerateArray().Select(field => field.GetString()!).Order().ToArray());
        var loginResponse = login.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        if (loginResponse.TryGetProperty("$ref", out var responseReference))
            loginResponse = document.RootElement.GetProperty("components").GetProperty("schemas")
                .GetProperty(responseReference.GetString()!.Split('/').Last());
        Assert.Equal(["accessToken", "expiresAt", "refreshToken", "refreshTokenExpiresAt", "tokenType"], loginResponse.GetProperty("properties").EnumerateObject().Select(field => field.Name).Order().ToArray());
        Assert.True(paths.GetProperty("/api/v1/auth/verify-email").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/v1/auth/resend-verification").TryGetProperty("post", out _));
        foreach (var (route, input, success) in new[]
        {
            ("verify-email", "token", "204"), ("resend-verification", "email", "202")
        })
        {
            var operation = paths.GetProperty("/api/v1/auth/" + route).GetProperty("post");
            Assert.True(operation.GetProperty("responses").TryGetProperty(success, out _));
            var schema = operation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema");
            if (schema.TryGetProperty("$ref", out var schemaReference))
                schema = document.RootElement.GetProperty("components").GetProperty("schemas")
                    .GetProperty(schemaReference.GetString()!.Split('/').Last());
            Assert.Equal(input, Assert.Single(schema.GetProperty("properties").EnumerateObject()).Name);
            Assert.Contains(schema.GetProperty("required").EnumerateArray(), required => required.GetString() == input);
        }
        var registration = paths.EnumerateObject().Single(path => path.Name == "/api/v1/auth/register");
        Assert.Equal("/api/v1/auth/register", registration.Name);
        Assert.True(registration.Value.TryGetProperty("post", out _));
        var requestSchema = registration.Value.GetProperty("post").GetProperty("requestBody")
            .GetProperty("content").GetProperty("application/json").GetProperty("schema");
        if (requestSchema.TryGetProperty("$ref", out var reference))
            requestSchema = document.RootElement.GetProperty("components").GetProperty("schemas")
                .GetProperty(reference.GetString()!.Split('/').Last());
        foreach (var field in new[] { "email", "password", "displayName", "role" })
            Assert.True(requestSchema.GetProperty("properties").TryGetProperty(field, out _), $"Missing registration input: {field}");
        foreach (var field in new[] { "email", "password", "displayName" })
            Assert.Contains(requestSchema.GetProperty("required").EnumerateArray(), required => required.GetString() == field);
        using var swagger = await client.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
        Assert.Contains("Swagger UI", await swagger.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/openapi/v1.json")]
    [InlineData("/swagger/index.html")]
    public async Task Documentation_IsNotExposedInProduction(string path)
    {
        await using var factory = new ApiFactory();
        using var client = CreateClient(factory);
        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/weatherforecast")]
    public async Task UnimplementedRoutes_UseTheSharedErrorFormat(string path)
    {
        await using var factory = new ApiFactory();
        using var client = CreateClient(factory);
        using var response = await client.GetAsync(path);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("not_found", document.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("requestId").GetString()));
        Assert.Equal(2, document.RootElement.EnumerateObject().Count());
    }

    private static HttpClient CreateClient(ApiFactory factory) => factory.CreateClient(
        new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

    private sealed class ApiFactory(
        string environment = "Production",
        string? connectionString = null, string? missingJwtSetting = null) : WebApplicationFactory<Program>
    {
        private readonly JwtTestSettings _jwt = new();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                var settings = _jwt.Configuration;
                settings["ConnectionStrings:DefaultConnection"] = connectionString;
                if (missingJwtSetting is not null) settings[missingJwtSetting] = "";
                configuration.AddInMemoryCollection(settings);
            });
        }
    }
}

// Real database access is opt-in and never falls back to a developer's secrets.
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string ConnectionVariable = "SMART_NUTRITION_TEST_CONNECTION_STRING";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
        {
            Skip = $"Set {ConnectionVariable} to run the real PostgreSQL check.";
        }
    }
}
