using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using SmartNutrition.Api.Data;
using SmartNutrition.Api.Features.Auth;

namespace SmartNutrition.Api.Tests;

// Real HTTP host + real PostgreSQL, isolated in a newly created, disposable schema.
// Public/application tables are never deleted, reset or used for committed test accounts.
internal sealed class RegistrationApiFactory : WebApplicationFactory<Program>
{
    private const string SchemaPrefix = "registration_api_test_";
    private readonly string _schema = SchemaPrefix + Guid.NewGuid().ToString("N");
    private readonly string _adminConnection;
    private readonly string _testConnection;
    private readonly IInterceptor? _interceptor;
    private readonly TimeProvider? _clock;
    private readonly IVerificationEmailSender? _sender;
    private IPasswordResetEmailSender? _resetSender;
    private IAdminEmailCodeSender? _adminCodeSender;
    private bool _adminEmailCodes;
    private bool _mealLogSharing;
    private bool _bodyMeasurementSharing;
    private bool _clientTaskSharing;
    private bool _waterLogSharing;
    private bool _labReports;
    private bool _labReportSharing;
    private Action<IServiceCollection>? _labServices;
    private string? _environment;
    private readonly bool _useSmtp;
    private readonly bool _includeAuthProbe;
    private readonly bool _webSessions;
    private readonly bool _useWebCertificate;
    private readonly string _keyRing = Path.Combine(Path.GetTempPath(), "nutrition-session-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _certificatePassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly CaptureLoggerProvider _logs = new();

    private RegistrationApiFactory(IInterceptor? interceptor, TimeProvider? clock, IVerificationEmailSender? sender,
        bool useSmtp, bool includeAuthProbe, bool webSessions, bool webCertificate)
    {
        var builder = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(PostgresFactAttribute.ConnectionVariable))
        {
            IncludeErrorDetail = false
        };
        _adminConnection = builder.ConnectionString;
        builder.SearchPath = _schema;
        _testConnection = builder.ConnectionString;
        _interceptor = interceptor;
        _clock = clock;
        _sender = sender;
        _useSmtp = useSmtp;
        _includeAuthProbe = includeAuthProbe;
        _webSessions = webSessions;
        _useWebCertificate = webSessions && (webCertificate || !OperatingSystem.IsWindows());
        if (_useWebCertificate)
        {
            Directory.CreateDirectory(_keyRing);
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=Synthetic test key protection", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            File.WriteAllBytes(Path.Combine(_keyRing, "protection.pfx"), certificate.Export(X509ContentType.Pkcs12, _certificatePassword));
        }
    }

    public static async Task<RegistrationApiFactory> CreateAsync(IInterceptor? interceptor = null,
        TimeProvider? clock = null, IVerificationEmailSender? sender = null, bool useSmtp = false, bool includeAuthProbe = false,
        bool webSessions = false, bool webCertificate = false, IPasswordResetEmailSender? resetSender = null,
        bool adminEmailCodes = false, IAdminEmailCodeSender? adminCodeSender = null, bool mealLogSharing = false,
        bool bodyMeasurementSharing = false, string? environment = null, bool clientTaskSharing = false, bool waterLogSharing = false,
        bool labReports = false, bool labReportSharing = false, Action<IServiceCollection>? labServices = null)
    {
        var factory = new RegistrationApiFactory(interceptor, clock, sender, useSmtp, includeAuthProbe, webSessions, webCertificate);
        factory._resetSender = resetSender;
        factory._adminEmailCodes = adminEmailCodes;
        factory._adminCodeSender = adminCodeSender;
        factory._mealLogSharing = mealLogSharing;
        factory._bodyMeasurementSharing = bodyMeasurementSharing;
        factory._clientTaskSharing = clientTaskSharing;
        factory._waterLogSharing = waterLogSharing;
        factory._labReports = labReports;
        factory._labReportSharing = labReportSharing;
        factory._labServices = labServices;
        factory._environment = environment;
        await using var connection = new NpgsqlConnection(factory._adminConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE SCHEMA \"{factory.CheckedSchemaName()}\"";
        await command.ExecuteNonQueryAsync();
        try
        {
            await using var scope = factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
            return factory;
        }
        catch
        {
            await factory.DisposeAsync();
            throw;
        }
    }

    public HttpClient Client(bool handleCookies = true) => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false, HandleCookies = handleCookies
    });

    public AppDbContext Database() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(_testConnection, postgres => postgres.MigrationsHistoryTable("__ef_migrations_history")).Options);

    public string Logs => string.Join(Environment.NewLine, _logs.Messages);
    public string KeyRing => _keyRing;
    public JwtTestSettings Jwt { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment ?? (_useSmtp || _adminEmailCodes ? "Development" : "Production"));
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _testConnection,
                ["Relationships:Sharing:MealLogsEnabled"] = _mealLogSharing.ToString(),
                ["Relationships:Sharing:WaterLogsEnabled"] = _waterLogSharing.ToString(),
                ["Relationships:Sharing:BodyMeasurementsEnabled"] = _bodyMeasurementSharing.ToString(),
                ["Relationships:Sharing:ClientTasksEnabled"] = _clientTaskSharing.ToString(),
                ["Relationships:Sharing:LabReportsEnabled"] = _labReportSharing.ToString(),
                ["LabReports:SyntheticDevelopmentEnabled"] = _labReports.ToString(),
                ["LabReports:LocalStoragePath"] = Path.Combine(_keyRing, "lab-documents"),
                ["Auth:AdminEmailCode:Enabled"] = _adminEmailCodes.ToString(),
                ["Auth:WebSession:Origin"] = _webSessions ? "https://localhost" : "",
                ["Auth:WebSession:KeyRingPath"] = _webSessions ? _keyRing : "",
                ["Auth:WebSession:KeyProtectionCertificatePath"] = _useWebCertificate ? Path.Combine(_keyRing, "protection.pfx") : "",
                ["Auth:WebSession:KeyProtectionCertificatePassword"] = _certificatePassword,
                ["Email:Smtp:Host"] = _useSmtp ? Environment.GetEnvironmentVariable("SMART_NUTRITION_TEST_SMTP_HOST") : _adminEmailCodes ? "127.0.0.1" : "",
                ["Email:Smtp:Port"] = _useSmtp ? Environment.GetEnvironmentVariable("SMART_NUTRITION_TEST_SMTP_PORT") : _adminEmailCodes ? "1025" : "587",
                ["Email:Smtp:FromAddress"] = _useSmtp ? Environment.GetEnvironmentVariable("SMART_NUTRITION_TEST_SMTP_FROM") : "",
                ["Email:Smtp:TlsMode"] = _useSmtp ? "None" : "StartTls",
                ["Email:Smtp:Username"] = "", ["Email:Smtp:Password"] = ""
            }.Concat(Jwt.Configuration)));
        builder.ConfigureLogging(logging => logging.ClearProviders().AddProvider(_logs));
        builder.ConfigureServices(services =>
        {
            // Tests scan explicitly; a background pass woken by an upload would race their assertions.
            foreach (var worker in services.Where(x => x.ImplementationType == typeof(SmartNutrition.Api.Features.LabReports.LabDocumentMaintenanceWorker)).ToArray())
                services.Remove(worker);
            _labServices?.Invoke(services);
            if (_adminCodeSender is not null)
            {
                services.RemoveAll<IAdminEmailCodeSender>();
                services.AddSingleton(_adminCodeSender);
            }
            if (_resetSender is not null)
            {
                services.RemoveAll<IPasswordResetEmailSender>();
                services.AddSingleton(_resetSender);
            }
            if (_includeAuthProbe) services.AddControllers().AddApplicationPart(typeof(LoginProbeController).Assembly);
            if (_interceptor is not null)
                services.AddDbContext<AppDbContext>(options => options.AddInterceptors(_interceptor));
            if (_clock is not null)
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(_clock);
            }
            if (_sender is not null)
            {
                services.RemoveAll<IVerificationEmailSender>();
                services.AddSingleton(_sender);
            }
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        // Each factory owns a distinct schema/pool. Release its idle connectors;
        // retaining one pool per finished test otherwise exhausts PostgreSQL.
        using (var pooled = new NpgsqlConnection(_testConnection)) NpgsqlConnection.ClearPool(pooled);
        await using var connection = new NpgsqlConnection(_adminConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        // Only the random schema created by this instance is eligible for cleanup.
        command.CommandText = $"DROP SCHEMA IF EXISTS \"{CheckedSchemaName()}\" CASCADE";
        await command.ExecuteNonQueryAsync();
        // The path is a private, randomly named test directory, never a deployment key ring.
        var keyName = Path.GetFileName(_keyRing);
        if (Path.GetDirectoryName(_keyRing) == Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) &&
            keyName.StartsWith("nutrition-session-test-", StringComparison.Ordinal) &&
            Guid.TryParseExact(keyName["nutrition-session-test-".Length..], "N", out _) && Directory.Exists(_keyRing))
            Directory.Delete(_keyRing, recursive: true);
    }

    private string CheckedSchemaName()
    {
        if (!_schema.StartsWith(SchemaPrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(_schema[SchemaPrefix.Length..], "N", out _))
            throw new InvalidOperationException("Refusing cleanup outside the isolated registration test schema.");
        return _schema;
    }

    private sealed class CaptureLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => new CaptureLogger(Messages);
        public void Dispose() { }

        private sealed class CaptureLogger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                messages.Enqueue(formatter(state, exception));
                if (exception is not null) messages.Enqueue(exception.ToString());
            }
        }
    }
}
