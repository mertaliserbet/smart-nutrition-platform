using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;
using SmartNutrition.Api.Features.Dietitians;
using SmartNutrition.Api.Features.Relationships;
using SmartNutrition.Api.Features.NutritionPlans;
using SmartNutrition.Api.Features.MealLogs;
using SmartNutrition.Api.Features.WaterLogs;
using SmartNutrition.Api.Features.PersonalNutritionTargets;
using SmartNutrition.Api.Features.BodyMeasurements;
using SmartNutrition.Api.Features.ClientTasks;
using SmartNutrition.Api.Features.HealthData;
using SmartNutrition.Api.Features.LabReports;
using SmartNutrition.Api.Features.FoodItems;
using SmartNutrition.Api.Features.FoodAnalyses;
using SmartNutrition.Api.Health;
using SmartNutrition.Api.Infrastructure;

if (args is ["--normalize-food-image"])
{
    Environment.ExitCode = await FoodImageNormalizer.RunAsync();
    return;
}

if (args is ["--inspect-lab-document"])
{
    Environment.ExitCode = await LabDocumentInspector.RunAsync();
    return;
}

if (args is ["--import-food-catalog"])
{
    Environment.ExitCode = await FoodCatalogImportCommand.RunAsync();
    return;
}

var adminSetup = args.Length == 3 && args[0] == "--initialize-admin";
var builder = WebApplication.CreateBuilder(adminSetup ? [] : args);

// Reuse Identity password hashing without adding default Identity endpoints or tables.
builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddSingleton<ILookupNormalizer, UpperInvariantLookupNormalizer>();
builder.Services.AddOptions<RegistrationPasswordPolicy>()
    .Bind(builder.Configuration.GetSection(RegistrationPasswordPolicy.SectionName));
builder.Services.AddScoped<UserRegistrationService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddJwtAuthentication(builder.Configuration);
builder.Services.AddWebSessionAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddScoped<UserLoginService>();
builder.Services.AddScoped<RefreshTokenService>();
builder.Services.AddHostedService<RefreshTokenCleanup>();
builder.Services.AddOptions<RefreshTokenOptions>().Bind(builder.Configuration.GetSection(RefreshTokenOptions.SectionName))
    .Validate(options => options.LifetimeDays is >= 1 and <= 365 && options.RequestsPerMinute > 0).ValidateOnStart();
builder.Services.AddScoped<CurrentUserService>();
builder.Services.AddSingleton<LoginPasswordVerifier>();
builder.Services.AddScoped<AdminMfaService>();
builder.Services.AddOptions<AdminEmailCodeOptions>().Bind(builder.Configuration.GetSection(AdminEmailCodeOptions.SectionName));
builder.Services.AddSingleton<AdminEmailCodeStore>();
builder.Services.AddScoped<AdminEmailCodeService>();
builder.Services.AddScoped<IAdminEmailCodeSender, SmtpVerificationEmailSender>();
builder.Services.AddScoped<DietitianApplicationService>();
builder.Services.AddScoped<RelationshipAccessService>();
builder.Services.AddScoped<RelationshipService>();
builder.Services.AddScoped<NutritionPlanService>();
builder.Services.AddScoped<NutritionPlanMealComparisonService>();
builder.Services.AddScoped<MealLogService>();
builder.Services.AddScoped<WaterLogService>();
builder.Services.AddScoped<PersonalNutritionTargetService>();
builder.Services.AddScoped<BodyMeasurementService>();
builder.Services.AddScoped<ClientTaskService>();
builder.Services.AddScoped<HealthDataService>();
builder.Services.AddScoped<ActivityLogService>();
builder.Services.AddScoped<ActivitySummaryService>();
builder.Services.AddScoped<FoodCatalogImporter>();
builder.Services.AddFoodAnalyses(builder.Configuration);
builder.Services.AddScoped<FoodAnalysisMatchingService>();
builder.Services.AddScoped<FoodAnalysisMealService>();
builder.Services.AddOptions<LabReportOptions>().Bind(builder.Configuration.GetSection("LabReports"));
builder.Services.AddSingleton<LabConsentPolicy>();
builder.Services.AddSingleton<LabReportAvailability>();
builder.Services.AddScoped<LabReportAccess>();
builder.Services.AddSingleton<ILabDocumentStorage, LocalLabDocumentStorage>();
builder.Services.AddSingleton<LabDocumentInspectionService>();
builder.Services.AddSingleton<LabUploadCapacity>();
builder.Services.AddOptions<LabDocumentScannerOptions>().Bind(builder.Configuration.GetSection("LabReports:Scanner"));
builder.Services.AddSingleton<ILabDocumentScanner, ClamAvLabDocumentScanner>();
builder.Services.AddScoped<LabDocumentMaintenance>();
builder.Services.AddSingleton<LabDocumentScanSignal>();
builder.Services.AddHostedService<LabDocumentMaintenanceWorker>();
builder.Services.AddLabAnalyses(builder.Configuration);
// Parser/storage failures are translated into technical errors before logging. Framework
// request logs can contain arbitrary caller paths/query values, so omit them for this host.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.Services.AddSingleton<RelationshipMutationLimits>();
builder.Services.AddOptions<RelationshipLimitOptions>().Bind(builder.Configuration.GetSection("Relationships:Limits"))
    .Validate(options => options.RequestsPerMinute > 0 && options.InvitationCodesPerMinute > 0).ValidateOnStart();
builder.Services.AddOptions<DietitianApplicationOptions>().Bind(builder.Configuration.GetSection("Dietitians:Application"))
    .Validate(options => options.RequestsPerMinute > 0).ValidateOnStart();
builder.Services.AddOptions<LoginOptions>().Bind(builder.Configuration.GetSection(LoginOptions.SectionName))
    .Validate(options => options.RequestsPerMinute > 0).ValidateOnStart();
builder.Services.AddOptions<EmailVerificationOptions>()
    .Bind(builder.Configuration.GetSection(EmailVerificationOptions.SectionName))
    .Validate(options => options.ResendCooldownSeconds > 0 && options.ResendRequestsPerMinute > 0 && options.QueueCapacity > 0)
    .ValidateOnStart();
builder.Services.AddOptions<SmtpOptions>().Bind(builder.Configuration.GetSection(SmtpOptions.SectionName));
builder.Services.AddScoped<IVerificationEmailSender, SmtpVerificationEmailSender>();
builder.Services.AddScoped<IPasswordResetEmailSender, SmtpVerificationEmailSender>();
builder.Services.AddScoped<PasswordResetService>();
builder.Services.AddOptions<PasswordResetOptions>().Bind(builder.Configuration.GetSection(PasswordResetOptions.SectionName))
    .Validate(options => options.ResendCooldownSeconds > 0 && options.RequestsPerMinute > 0 &&
        options.ConsumeRequestsPerMinute > 0 && options.QueueCapacity > 0).ValidateOnStart();
builder.Services.AddSingleton<PasswordResetEmailQueue>();
builder.Services.AddHostedService(services => services.GetRequiredService<PasswordResetEmailQueue>());
builder.Services.AddHostedService<PasswordResetCleanup>();
builder.Services.AddScoped<EmailVerificationService>();
builder.Services.AddSingleton<VerificationEmailQueue>();
builder.Services.AddHostedService(services => services.GetRequiredService<VerificationEmailQueue>());
builder.Services.AddRateLimiter(options =>
{
    var settings = builder.Configuration.GetSection(EmailVerificationOptions.SectionName).Get<EmailVerificationOptions>() ?? new();
    options.OnRejected = (context, _) => new ValueTask(ApiErrors.WriteAsync(context.HttpContext, StatusCodes.Status429TooManyRequests));
    options.AddPolicy("resend-verification", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = settings.ResendRequestsPerMinute, Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0, AutoReplenishment = true
        }));
    var loginSettings = builder.Configuration.GetSection(LoginOptions.SectionName).Get<LoginOptions>() ?? new();
    options.AddPolicy("admin-email-code", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 5, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    var resetSettings = builder.Configuration.GetSection(PasswordResetOptions.SectionName).Get<PasswordResetOptions>() ?? new();
    foreach (var (policy, limit) in new[] { ("password-reset-request", resetSettings.RequestsPerMinute),
                 ("password-reset-consume", resetSettings.ConsumeRequestsPerMinute) })
        options.AddPolicy(policy, context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
            { PermitLimit = limit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    var refreshSettings = builder.Configuration.GetSection(RefreshTokenOptions.SectionName).Get<RefreshTokenOptions>() ?? new();
    foreach (var policy in new[] { "refresh", "logout" })
        options.AddPolicy(policy, context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
            { PermitLimit = refreshSettings.RequestsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    var applicationSettings = builder.Configuration.GetSection("Dietitians:Application").Get<DietitianApplicationOptions>() ?? new();
    options.AddPolicy("dietitian-application", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = applicationSettings.RequestsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = loginSettings.RequestsPerMinute, Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0, AutoReplenishment = true
        }));
    var webSettings = builder.Configuration.GetSection(WebSessionOptions.SectionName).Get<WebSessionOptions>() ?? new();
    options.AddPolicy("csrf", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = webSettings.CsrfRequestsPerMinute, Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0, AutoReplenishment = true
        }));
});

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
    })
    .ConfigureApiBehaviorOptions(options =>
    {
        // Keep MVC status errors (including unsupported media type) in the shared error envelope.
        options.SuppressMapClientErrors = true;
        options.InvalidModelStateResponseFactory = context =>
            new Microsoft.AspNetCore.Mvc.BadRequestObjectResult(
                ApiErrors.Create(context.HttpContext, StatusCodes.Status400BadRequest));
    });
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
});

builder.Services.AddDbContext<AppDbContext>(options =>
{
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
    if (!string.IsNullOrWhiteSpace(connectionString))
        connectionString = new NpgsqlConnectionStringBuilder(connectionString) { IncludeErrorDetail = false }.ConnectionString;
    options.UseNpgsql(
        connectionString,
        postgres => postgres.MigrationsHistoryTable("__ef_migrations_history"))
        .EnableSensitiveDataLogging(false);
});
builder.Services.AddHealthChecks()
    .AddCheck<PostgresHealthCheck>("postgresql", tags: ["ready"], timeout: TimeSpan.FromSeconds(5));

if (builder.Environment.IsDevelopment())
{
    builder.Services.AddOpenApi("v1");
}

var app = builder.Build();

if (adminSetup)
{
    Environment.ExitCode = await AdminBootstrap.RunAsync(app.Services, args[1], args[2]);
    await app.DisposeAsync();
    return;
}

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api/v1/auth", StringComparison.OrdinalIgnoreCase) ||
        context.Request.Path.StartsWithSegments("/api/v1/activity-logs", StringComparison.OrdinalIgnoreCase) ||
        context.Request.Path.StartsWithSegments("/api/v1/wearable-connections", StringComparison.OrdinalIgnoreCase) ||
        context.Request.Path.StartsWithSegments("/api/v1/health-metric-samples", StringComparison.OrdinalIgnoreCase) ||
        context.Request.Path.StartsWithSegments("/api/v1/lab-reports", StringComparison.OrdinalIgnoreCase) ||
        context.Request.Path.StartsWithSegments("/api/v1/food-analyses", StringComparison.OrdinalIgnoreCase) ||
        context.Request.Path.StartsWithSegments("/api/v1/consent-records", StringComparison.OrdinalIgnoreCase) ||
        context.Request.Path.StartsWithSegments("/api/v1/data-sharing-permissions", StringComparison.OrdinalIgnoreCase) ||
        (context.Request.Path.StartsWithSegments("/api/v1/dietitian/clients", StringComparison.OrdinalIgnoreCase) &&
            context.Request.Path.Value?.Contains("/lab-reports", StringComparison.OrdinalIgnoreCase) == true))
        context.Response.OnStarting(() =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Task.CompletedTask;
        });
    await next(context);
});
app.UseExceptionHandler(handler => handler.Run(context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    var status = error is ResourceOperationException denied ? denied.StatusCode : error is BadHttpRequestException
        { StatusCode: StatusCodes.Status413PayloadTooLarge }
        ? StatusCodes.Status413PayloadTooLarge
        : StatusCodes.Status500InternalServerError;
    if (status == 401 && context.Request.Headers.ContainsKey("Authorization")) context.Response.Headers.WWWAuthenticate = "Bearer";
    return ApiErrors.WriteAsync(context, status, (error as ResourceOperationException)?.Code);
}));
app.UseStatusCodePages(context =>
    ApiErrors.WriteAsync(context.HttpContext, context.HttpContext.Response.StatusCode));
app.Use(WebSessionAuthentication.GuardAsync);
app.UseHttpsRedirection();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
        options.SwaggerEndpoint("/openapi/v1.json", "Smart Nutrition API v1"));
}

// Infrastructure probes are separate from the versioned business API.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready")
});
app.MapControllers();

app.Run();

// Allows the integration test host to reference the minimal hosting entry point.
public partial class Program { }
