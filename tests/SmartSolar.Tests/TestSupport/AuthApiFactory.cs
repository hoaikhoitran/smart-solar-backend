using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SmartSolar.Infrastructure.Persistence;
using SmartSolar.Modules.Common.Messaging;
using SmartSolar.Modules.SolarSimulation.Energy;

namespace SmartSolar.Tests.TestSupport;

/// <summary>
/// Runs the real API pipeline (validation, envelope, rate limiting, controller)
/// against an in-memory SQLite database and a fake event publisher.
/// </summary>
public sealed class AuthApiFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("Filename=:memory:");
    private readonly Dictionary<string, string?> _settings;

    public AuthApiFactory(Dictionary<string, string?>? settings = null)
    {
        _connection.Open();
        _settings = settings ?? new Dictionary<string, string?>();
    }

    public FakeIntegrationEventPublisher Publisher { get; } = new();

    /// <summary>Synthetic providers: integration tests never call PVGIS or NASA POWER.</summary>
    public FakePvEnergyEstimator PvEnergy { get; } = new();

    public FakeClimateContextProvider Climate { get; } = new();

    /// <summary>Pretends the broker and SMTP are both on, so admin flows publish their links to <see cref="Publisher"/>.</summary>
    public bool EmailCanDeliver { get; init; }

    /// <summary>Extra service replacements (for example synthetic storage or RAG clients).</summary>
    public Action<IServiceCollection>? ConfigureTestServices { get; init; }

    /// <summary>Controllable clock and in-memory cache behind the simulation result cache (never a real Redis).</summary>
    public FixedTimeProvider SimulationTime { get; } = new(DateTimeOffset.UtcNow);

    private FakeDistributedCache? _simulationCache;

    public FakeDistributedCache SimulationCache => _simulationCache ??= new FakeDistributedCache(SimulationTime);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        // AddInfrastructure requires a non-empty connection string; the real
        // provider is replaced below, so this value is never used to connect.
        builder.UseSetting("ConnectionStrings:DefaultConnection", "Host=localhost;Database=unused");
        // No background provider calls in tests (the regional climate warm-up would call the fake providers outside any test).
        builder.UseSetting("SolarSimulation:RegionalBaseline:WarmClimateOnStartup", "false");
        builder.UseSetting("SolarSimulation:RegionalBaseline:PreloadPvOnStartup", "false");
        builder.UseSetting("Frontend:EmailVerificationUrl", "https://app.test/verify-email");
        builder.UseSetting("Frontend:PasswordResetUrl", "https://app.test/reset-password");

        // Test-only signing key; production supplies its own from the environment.
        builder.UseSetting("Jwt:Issuer", "SmartSolar");
        builder.UseSetting("Jwt:Audience", "SmartSolarClients");
        builder.UseSetting("Jwt:SigningKey", "integration-test-signing-key-32-bytes!!");
        builder.UseSetting("Jwt:AccessTokenLifetimeMinutes", "15");

        // Generous limits by default so unrelated tests are not throttled;
        // the rate-limit test supplies its own values.
        builder.UseSetting("RateLimiting:Register:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:VerifyEmail:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:ResendVerification:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:Login:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:Refresh:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:ForgotPassword:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:ResetPassword:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:ChangePassword:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:CatalogRead:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:CatalogWrite:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:SimulationWrite:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:SchedulingRead:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:SchedulingWrite:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:AdminUsersRead:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:AdminUsersWrite:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:AdminUsersRecovery:PermitLimit", "1000");
        foreach (var policy in SmartSolar.Api.Extensions.RateLimitingExtensions.InstallationWorkflowPolicies
                     .Concat(SmartSolar.Api.Extensions.RateLimitingExtensions.KnowledgeBasePolicies)
                     .Concat(SmartSolar.Api.Extensions.RateLimitingExtensions.SystemSettingsPolicies)
                     .Concat(SmartSolar.Api.Extensions.RateLimitingExtensions.IotMonitoringPolicies)
                     .Concat(SmartSolar.Api.Extensions.RateLimitingExtensions.PortalPolicies))
        {
            builder.UseSetting($"{policy.Section}:PermitLimit", "1000");
        }
        // Installation Flow background sweeps are driven explicitly by tests.
        builder.UseSetting("Payments:ReconciliationWorkerEnabled", "false");
        builder.UseSetting("Installation:ScheduleWorkerEnabled", "false");
        builder.UseSetting("Rag:IngestionWorkerEnabled", "false");
        // The escalation worker is driven explicitly by tests.
        builder.UseSetting("Scheduling:EscalationWorkerEnabled", "false");
        builder.UseSetting("AfterSales:WorkerEnabled", "false");
        // The dispatch sweep starts at host start and would share the single in-memory SQLite connection
        // with the test's requests; a concurrent DbContext then fails (SQLite Error 5) and surfaces as a
        // spurious 401 or 500. Dispatch tests drive DispatchSweepService explicitly.
        builder.UseSetting("Dispatch:WorkerEnabled", "false");
        builder.UseSetting("RateLimiting:IotTelemetryIngestPerIp:PermitLimit", "1000");
        // The password-reset outbox worker is driven explicitly by tests (PasswordResetDispatcher.SweepAsync).
        builder.UseSetting("Auth:PasswordReset:DispatchWorkerEnabled", "false");

        foreach (var (key, value) in _settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<AppDbContext>();
            services.AddDbContext<AppDbContext>((provider, options) =>
            {
                options
                    .UseSqlite(_connection, sqlite => sqlite
                        .ExecutionStrategy(dependencies => new TestRetryingExecutionStrategy(dependencies)))
                    .ReplaceService<IModelCustomizer, SqliteCatalogModelCustomizer>();
                // Same optional post-commit realtime hook as production (only when Realtime:Enabled registered it).
                if (provider.GetService<SmartSolar.Infrastructure.Persistence.Realtime.RealtimeNotificationInterceptor>() is { } realtime)
                    options.AddInterceptors(realtime);
            });

            services.RemoveAll<IIntegrationEventPublisher>();
            services.AddSingleton<IIntegrationEventPublisher>(Publisher);

            services.RemoveAll<IPvEnergyEstimator>();
            services.AddSingleton<IPvEnergyEstimator>(PvEnergy);
            services.RemoveAll<IClimateContextProvider>();
            services.AddSingleton<IClimateContextProvider>(Climate);
            services.RemoveAll<SmartSolar.Modules.Common.Email.IEmailDeliveryStatus>();
            services.AddSingleton<SmartSolar.Modules.Common.Email.IEmailDeliveryStatus>(
                new SmartSolar.Infrastructure.Email.ConfiguredEmailDeliveryStatus(EmailCanDeliver));
            services.RemoveAll<SmartSolar.Modules.SolarSimulation.Contracts.Caching.ISimulationResultCache>();
            services.AddSingleton<SmartSolar.Modules.SolarSimulation.Contracts.Caching.ISimulationResultCache>(sp =>
                new SmartSolar.Infrastructure.Caching.DistributedSimulationResultCache(
                    SimulationCache,
                    sp.GetRequiredService<SmartSolar.Modules.SolarSimulation.Options.SolarSimulationOptions>(),
                    SimulationTime,
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<SmartSolar.Infrastructure.Caching.DistributedSimulationResultCache>.Instance));
            ConfigureTestServices?.Invoke(services);

            // Create the schema before the host starts, because startup seeding
            // writes roles into this database.
            var sp = services.BuildServiceProvider();
            using var scope = sp.CreateScope();
            scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        });
    }

    public AppDbContext CreateDbContext()
        => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .ReplaceService<IModelCustomizer, SqliteCatalogModelCustomizer>()
            .Options);

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
        {
            _connection.Dispose();
        }
    }
}

internal static class ServiceCollectionTestExtensions
{
    public static void RemoveAll<T>(this IServiceCollection services)
    {
        foreach (var descriptor in services.Where(d => d.ServiceType == typeof(T)).ToList())
        {
            services.Remove(descriptor);
        }
    }
}
