using SmartSolar.Modules.SolarSimulation.Regional;

namespace SmartSolar.Api.Background;

/// <summary>
/// Startup warm-up of the configuration-independent 2025 HCMC regional climate aggregate (NASA POWER at every regional sample), so the
/// first simulation does not spend its provider budget on it. Best effort: readiness does not depend on it, a failure is only logged
/// (simulations then compute it within their own budget, or report the climate context as FAILED — never as zero).
/// Then the configured PV reference configurations are provisioned (<see cref="RegionalBaselinePreloader"/>): complete aggregates are cached
/// and persisted, so simulations with exactly those parameters keep working after a cache loss and during a PVGIS outage.
/// </summary>
public sealed class RegionalClimateWarmupService(IServiceScopeFactory scopes, RegionalBaselineRuntime runtime, ILogger<RegionalClimateWarmupService> logger)
    : BackgroundService
{
    private static readonly TimeSpan Budget = TimeSpan.FromMinutes(3);
    private const int PvPreloadAttempts = 4;
    private static readonly TimeSpan PvPreloadRetryDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Let the host finish starting before any outbound call.
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            if (runtime.Options.WarmClimateOnStartup) await WarmClimateAsync(stoppingToken);
            await PreloadPvAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task PreloadPvAsync(CancellationToken stoppingToken)
    {
        var configurations = runtime.Options.PreloadPvConfigurations;
        if (!runtime.Options.PreloadPvOnStartup || configurations.Count == 0) return;
        try
        {
            using var scope = scopes.CreateScope();
            var provider = scope.ServiceProvider.GetRequiredService<IRegionalSolarBaselineProvider>();
            var attemptTimeout = TimeSpan.FromSeconds(runtime.Options.ComputationBudgetSeconds + 10);
            var complete = await RegionalBaselinePreloader.PreloadPvAsync(provider, configurations, PvPreloadAttempts, attemptTimeout, PvPreloadRetryDelay,
                logger, stoppingToken);
            logger.LogInformation("Regional PVGIS baseline preload: {Complete}/{Total} configurations complete.", complete, configurations.Count);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Regional PVGIS baseline preload failed.");
        }
    }

    private async Task WarmClimateAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(Budget);
            using var scope = scopes.CreateScope();
            var provider = scope.ServiceProvider.GetRequiredService<IRegionalSolarBaselineProvider>();
            var started = DateTimeOffset.UtcNow;
            var result = await provider.GetClimateBaselineAsync(timeout.Token);
            if (result.Succeeded)
                logger.LogInformation("Regional climate baseline ready: {Succeeded}/{Total} samples, quality {Quality}, {Ms} ms.",
                    result.Coverage!.SucceededSampleCount, result.Coverage.SampleCount, result.Coverage.Quality, (DateTimeOffset.UtcNow - started).TotalMilliseconds);
            else
                logger.LogWarning("Regional climate baseline warm-up did not complete: {Code}.", result.Failure?.Code);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Regional climate baseline warm-up failed.");
        }
    }
}
