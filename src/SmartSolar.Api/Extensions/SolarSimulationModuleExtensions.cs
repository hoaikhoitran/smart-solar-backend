using SmartSolar.Modules.SolarSimulation.CreateSimulation;
using SmartSolar.Modules.SolarSimulation.GetSimulation;
using SmartSolar.Modules.SolarSimulation.Options;
using SmartSolar.Modules.SolarSimulation.Regional;
using SmartSolar.Modules.SolarSimulation.SelectSimulation;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace SmartSolar.Api.Extensions;

public static class SolarSimulationModuleExtensions
{
    /// <summary>
    /// Registers simulation handlers and the "SolarSimulation" options. Options are validated at
    /// startup; every value is a configurable assumption or computational limit (installation in mm).
    /// Validators live in the Modules assembly already scanned by AddIdentityModule.
    /// </summary>
    public static IServiceCollection AddSolarSimulationModule(this IServiceCollection services, IConfiguration configuration)
    {
        var options = new SolarSimulationOptions();
        configuration.GetSection(SolarSimulationOptions.SectionName).Bind(options);
        Validate(options);

        services.AddSingleton(options);
        services.AddSingleton<SimulationSingleFlight>();
        // The regional dataset is loaded and verified now: an enabled but missing or altered dataset stops the host at startup
        // (never a silent fallback to a single point). Shared by simulations and the solar advisor.
        services.AddSingleton(RegionalBaselineRuntime.Create(options.RegionalBaseline, AppContext.BaseDirectory));
        services.AddScoped<IRegionalSolarBaselineProvider, RegionalSolarBaselineProvider>();
        if (options.RegionalBaseline.Enabled && (options.RegionalBaseline.WarmClimateOnStartup
            || (options.RegionalBaseline.PreloadPvOnStartup && options.RegionalBaseline.PreloadPvConfigurations.Count > 0)))
            services.AddHostedService<Background.RegionalClimateWarmupService>();
        services.AddScoped<CreateSimulationHandler>();
        services.AddScoped<GetSimulationHandler>();
        services.AddScoped<ListSimulationsHandler>();
        services.AddScoped<SelectSimulationHandler>();
        // The result cache and snapshot store are registered by AddInfrastructure.
        services.TryAddSingleton(TimeProvider.System);

        return services;
    }

    private static void Validate(SolarSimulationOptions o)
    {
        var errors = new List<string>();
        var limits = o.Limits;
        var d = o.PreliminaryDefaults;

        void Spacing(string name, decimal? value, decimal max)
        {
            if (value is { } v && (v < 0 || v > max)) errors.Add($"SolarSimulation:PreliminaryDefaults:{name} must be between 0 and {max} mm.");
        }

        if (limits.MaxSurfaceSideM <= 0 || limits.MaxPlacements <= 0 || limits.MaxObstacles < 0 || limits.MaxObstacleNameLength <= 0
            || limits.MaxObstacleHeightM < 0 || limits.MaxSpacingMm <= 0 || limits.MaxRackClearanceMm < 0
            || limits.MaxLayoutWorkUnits < 100_000 || limits.MaxLayoutWorkUnits > 1_000_000_000
            || limits.MinSystemLossPercent < 0 || limits.MaxSystemLossPercent < limits.MinSystemLossPercent || limits.MaxSystemLossPercent >= 100)
        {
            errors.Add("SolarSimulation:Limits contains an out-of-range value.");
        }

        Spacing(nameof(d.PanelGapMm), d.PanelGapMm, limits.MaxSpacingMm);
        Spacing(nameof(d.FlushRowGapMm), d.FlushRowGapMm, limits.MaxSpacingMm);
        Spacing(nameof(d.RackRowGapFallbackMm), d.RackRowGapFallbackMm, limits.MaxSpacingMm);
        Spacing(nameof(d.EdgeSetbackMm), d.EdgeSetbackMm, limits.MaxSpacingMm);
        Spacing(nameof(d.ObstacleClearanceMm), d.ObstacleClearanceMm, limits.MaxSpacingMm);
        Spacing(nameof(d.RackLowEdgeClearanceMm), d.RackLowEdgeClearanceMm, limits.MaxRackClearanceMm);
        if (d.ModuleThicknessMm is { } t && (t <= 0 || t > 200)) errors.Add("SolarSimulation:PreliminaryDefaults:ModuleThicknessMm must be greater than 0 and at most 200 mm.");

        if (o.DefaultSystemLossPercent < limits.MinSystemLossPercent || o.DefaultSystemLossPercent > limits.MaxSystemLossPercent)
            errors.Add("SolarSimulation:DefaultSystemLossPercent must lie within the system loss limits.");
        if (o.LayoutOffsetSamples is < 1 or > 200) errors.Add("SolarSimulation:LayoutOffsetSamples must be between 1 and 200.");
        if (o.ProviderBudgetSeconds is < 1 or > 120) errors.Add("SolarSimulation:ProviderBudgetSeconds must be between 1 and 120.");
        if (o.RackSupportHeightWarningMm <= 0) errors.Add("SolarSimulation:RackSupportHeightWarningMm must be positive.");
        if (o.ResultTtlMinutes is < 1 or > 10080) errors.Add("SolarSimulation:ResultTtlMinutes must be between 1 and 10080 (7 days).");
        if (o.MaxRecentResults is < 1 or > 20) errors.Add("SolarSimulation:MaxRecentResults must be between 1 and 20.");
        if (o.Snapshots.Enabled && string.IsNullOrWhiteSpace(o.Snapshots.Bucket))
            errors.Add("SolarSimulation:Snapshots:Bucket is required when SolarSimulation:Snapshots:Enabled is true.");
        if (o.Snapshots.TimeoutSeconds is < 1 or > 120) errors.Add("SolarSimulation:Snapshots:TimeoutSeconds must be between 1 and 120.");
        if (o.Snapshots.MaxSnapshotBytes is < 1024 or > 64L * 1024 * 1024) errors.Add("SolarSimulation:Snapshots:MaxSnapshotBytes must be between 1 KiB and 64 MiB.");
        if (o.DeclaredAreaMismatchRatio < 0) errors.Add("SolarSimulation:DeclaredAreaMismatchRatio must not be negative.");
        var r = o.RegionalBaseline;
        if (r.MaxConcurrentPvgisRequests is < 1 or > 16 || r.MaxConcurrentNasaRequests is < 1 or > 16)
            errors.Add("SolarSimulation:RegionalBaseline:MaxConcurrent*Requests must be between 1 and 16.");
        if (r.MinCoveredWeightFraction is <= 0m or > 1m) errors.Add("SolarSimulation:RegionalBaseline:MinCoveredWeightFraction must be in (0, 1].");
        if (r.CacheHours is < 1 or > 8760) errors.Add("SolarSimulation:RegionalBaseline:CacheHours must be between 1 and 8760.");
        if (r.ComputationBudgetSeconds is < 5 or > 120) errors.Add("SolarSimulation:RegionalBaseline:ComputationBudgetSeconds must be between 5 and 120.");
        if (r.SampleRecoveryMaxSamples is < 0 or > 26 || r.SampleRecoveryRounds is < 0 or > 3 || r.SampleRecoveryDelayMilliseconds is < 0 or > 10_000
            || r.SampleRecoveryDeadlineMarginMilliseconds < 0 || r.SampleRecoveryDeadlineMarginMilliseconds >= r.ComputationBudgetSeconds * 1000)
            errors.Add("SolarSimulation:RegionalBaseline:SampleRecovery* is out of range (max samples 0–26, rounds 0–3, delay 0–10000 ms, margin below the computation budget).");
        if (r.Enabled && string.IsNullOrWhiteSpace(r.DatasetDirectory)) errors.Add("SolarSimulation:RegionalBaseline:DatasetDirectory is required.");
        if (r.PreloadPvConfigurations.Count > 50
            || r.PreloadPvConfigurations.Any(c => c is null || c.SystemLossPercent < limits.MinSystemLossPercent || c.SystemLossPercent > limits.MaxSystemLossPercent
                || c.TiltDegree is < 0 or > 90 || c.CompassAzimuthDegree is < 0 or > 360
                || c.MountingPlace is not (SmartSolar.Modules.SolarSimulation.Energy.PvgisMountingPlaces.Building or SmartSolar.Modules.SolarSimulation.Energy.PvgisMountingPlaces.Free)))
            errors.Add("SolarSimulation:RegionalBaseline:PreloadPvConfigurations allows at most 50 entries, each with a system loss within the limits, tilt 0–90, azimuth 0–360 and mounting place 'building' or 'free'.");
        if (o.Shading.StartSolarHour < 0 || o.Shading.EndSolarHour > 24 || o.Shading.StartSolarHour > o.Shading.EndSolarHour
            || o.Shading.StepMinutes <= 0 || o.Shading.DeclinationDegree is < 0 or > 23.5)
            errors.Add("SolarSimulation:Shading contains an out-of-range value.");

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }
    }
}
