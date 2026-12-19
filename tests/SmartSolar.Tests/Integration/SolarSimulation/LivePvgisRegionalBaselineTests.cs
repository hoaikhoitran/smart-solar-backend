using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SmartSolar.Infrastructure.Caching;
using SmartSolar.Infrastructure.ExternalProviders;
using SmartSolar.Modules.Common.Caching;
using SmartSolar.Modules.SolarSimulation.Energy;
using SmartSolar.Modules.SolarSimulation.Regional;
using SmartSolar.Tests.TestSupport;
using Xunit.Abstractions;

namespace SmartSolar.Tests.Integration.SolarSimulation;

/// <summary>Runs only with SMARTSOLAR_LIVE_PROVIDERS=1: these tests call the REAL PVGIS and NASA POWER APIs.</summary>
public sealed class LiveProviderFactAttribute : FactAttribute
{
    public const string Variable = "SMARTSOLAR_LIVE_PROVIDERS";

    public LiveProviderFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1") Skip = $"Set {Variable}=1 to call the real PVGIS and NASA POWER APIs.";
    }
}

/// <summary>
/// Measures the regional baseline against the REAL providers with the production registration (typed clients, resilience pipeline, primary
/// handler, regional gates and budgets) and the production default options; only the concurrency is controlled. Every HTTP attempt (including
/// each retry) is recorded below the resilience handler. Public coordinates of the shipped regional dataset only; no customer data.
/// </summary>
public sealed class LivePvgisRegionalBaselineTests(ITestOutputHelper output)
{
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed record Attempt(string Operation, double Milliseconds, int? Status, bool SetsLoadBalancerCookie, string? Error);

    private sealed class Recorder(ConcurrentQueue<Attempt> sink) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var operation = request.RequestUri!.AbsolutePath.Split('/')[^1];
            var watch = Stopwatch.StartNew();
            try
            {
                var response = await base.SendAsync(request, cancellationToken);
                var cookie = response.Headers.TryGetValues("Set-Cookie", out var values) && values.Any(v => v.StartsWith("jrc_cookie=", StringComparison.Ordinal));
                sink.Enqueue(new(operation, watch.Elapsed.TotalMilliseconds, (int)response.StatusCode, cookie, null));
                return response;
            }
            catch (Exception ex)
            {
                var inner = ex;
                while (inner.InnerException is not null) inner = inner.InnerException;
                sink.Enqueue(new(operation, watch.Elapsed.TotalMilliseconds, null, false, $"{ex.GetType().Name}: {inner.GetType().Name}: {inner.Message}"));
                throw;
            }
        }
    }

    private sealed class Host : IAsyncDisposable
    {
        public required ServiceProvider Services { get; init; }
        public required ConcurrentQueue<Attempt> Attempts { get; init; }
        public required RegionalBaselineRuntime Runtime { get; init; }
        public IRegionalSolarBaselineProvider Provider() => Services.CreateScope().ServiceProvider.GetRequiredService<IRegionalSolarBaselineProvider>();
        public ICacheStore Cache => Services.GetRequiredService<ICacheStore>();
        public IPvEnergyEstimator Pvgis() => Services.CreateScope().ServiceProvider.GetRequiredService<IPvEnergyEstimator>();
        public ValueTask DisposeAsync() => Services.DisposeAsync();
    }

    private static Host Create(int maxConcurrentPvgis)
    {
        var attempts = new ConcurrentQueue<Attempt>();
        var services = new ServiceCollection();
        // Production defaults of every provider option; SMARTSOLAR_LIVE_CFG_Providers__Pvgis__<Option> overrides one for an experiment.
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables("SMARTSOLAR_LIVE_CFG_").Build();
        services.AddLogging();
        services.AddDistributedMemoryCache();                     // production cache store when Redis is disabled
        services.AddSingleton<ICacheStore, RedisCacheStore>();
        services.AddSingleton(TimeProvider.System);
        var pvgis = ExternalProvidersRegistration.AddPvgisClient(services, configuration).AddHttpMessageHandler(() => new Recorder(attempts));
        // Diagnostic variants of the primary handler (SMARTSOLAR_LIVE_PVGIS_HANDLER); unset = the production registration as is.
        switch (Environment.GetEnvironmentVariable("SMARTSOLAR_LIVE_PVGIS_HANDLER"))
        {
            case "default-with-cookies":
                pvgis.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler());
                break;
            case "no-cookies":
                pvgis.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { UseCookies = false });
                break;
            case "cookies-no-connection-reuse":
                pvgis.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.Zero });
                break;
        }
        ExternalProvidersRegistration.AddNasaPowerClient(services, configuration);
        var runtime = RegionalTestSupport.Runtime(new RegionalBaselineOptions
        {
            MaxConcurrentPvgisRequests = maxConcurrentPvgis, WarmClimateOnStartup = false,
        });
        services.AddSingleton(runtime);
        services.AddScoped<IRegionalSolarBaselineProvider, RegionalSolarBaselineProvider>();
        return new Host { Services = services.BuildServiceProvider(), Attempts = attempts, Runtime = runtime };
    }

    private void Report(string label, IReadOnlyCollection<Attempt> attempts, double wallMs, params RegionalPvResult[] results)
    {
        var pvcalc = attempts.Where(a => a.Operation == "PVcalc").ToList();
        var ok = pvcalc.Where(a => a.Status == 200).Select(a => a.Milliseconds).OrderBy(x => x).ToList();
        output.WriteLine($"[{label}] wall {wallMs:F0} ms; PVcalc attempts {pvcalc.Count} (200: {ok.Count}, failed: {pvcalc.Count(a => a.Status != 200)}), "
                         + $"responses setting jrc_cookie {pvcalc.Count(a => a.SetsLoadBalancerCookie)}; "
                         + (ok.Count > 0 ? $"latency median {ok[ok.Count / 2]:F0} ms, max {ok[^1]:F0} ms" : "no successful attempt"));
        foreach (var error in pvcalc.Where(a => a.Error is not null || a.Status != 200).GroupBy(a => a.Error ?? $"HTTP {a.Status}"))
            output.WriteLine($"    {error.Count()} × {error.Key}");
        foreach (var r in results)
            output.WriteLine(r.Succeeded
                ? $"    baseline {r.Baseline!.Coverage.Quality} {r.Baseline.Coverage.SucceededSampleCount}/{r.Baseline.Coverage.SampleCount} covered {r.Baseline.Coverage.CoveredWeightFraction} annual {Math.Round(r.Baseline.AnnualSpecificYieldKwhPerKwp, 1)} kWh/kWp"
                : $"    failed {r.Failure!.Code}: {r.Failure.Message} (missing {string.Join(", ", r.Coverage?.MissingLocationIds ?? [])})");
    }

    private static async Task<(RegionalPvResult Building, RegionalPvResult Free, double WallMs)> FlushSimulationAsync(Host host, decimal tilt)
    {
        // A flush-mounted simulation: both mounting places in parallel, exactly as CreateSimulationHandler requests them.
        var watch = Stopwatch.StartNew();
        var building = host.Provider().GetPvBaselineAsync(new RegionalPvRequest(14m, tilt, 180m, PvgisMountingPlaces.Building), None);
        var free = host.Provider().GetPvBaselineAsync(new RegionalPvRequest(14m, tilt, 180m, PvgisMountingPlaces.Free), None);
        await Task.WhenAll(building, free);
        return (building.Result, free.Result, watch.Elapsed.TotalMilliseconds);
    }

    /// <summary>The PvgisV53Client per-sample cache key (mirrors the client: 1 kWp reference, compass 180° = PVGIS aspect 0).</summary>
    private static string SampleKey(RegionalSample s, decimal tilt, string place)
        => string.Join(':', "solar", "pvgis", "5.3", Inv(Math.Round(s.Latitude, 4)), Inv(Math.Round(s.Longitude, 4)), Inv(1.000m), Inv(14m), Inv(tilt), Inv(0.00m), place, "crystSi", "h1");

    private static string Inv(decimal d) => (d / 1.0000000000000000000000000000m).ToString(System.Globalization.CultureInfo.InvariantCulture);

    [LiveProviderFact]
    public async Task Regional_PVGIS_baseline_with_production_settings_completes_reuses_samples_and_recovers_only_the_missing_ones()
    {
        var concurrency = int.TryParse(Environment.GetEnvironmentVariable("SMARTSOLAR_LIVE_PVGIS_CONCURRENCY"), out var c) ? c : new RegionalBaselineOptions().MaxConcurrentPvgisRequests;
        var tilt = 10m + DateTimeOffset.UtcNow.Second % 7;   // any tilt; the local cache is empty in every run
        await using var host = Create(concurrency);

        // 1. Cold flush simulation: 2 × 26 PVcalc requests through the regional gate.
        var cold = await FlushSimulationAsync(host, tilt);
        var coldAttempts = host.Attempts.ToList();
        Report($"cold flush, concurrency {concurrency}, tilt {tilt}", coldAttempts, cold.WallMs, cold.Building, cold.Free);

        // 2. A later attempt of a different aggregate over the same samples (another coverage threshold => another aggregate key, same sample
        //    keys): every sample comes from the per-sample cache, no request.
        var sink = host.Attempts;
        var before = sink.Count;
        var reuseHost = new RegionalSolarBaselineProvider(RegionalTestSupport.Runtime(new RegionalBaselineOptions
            { MaxConcurrentPvgisRequests = concurrency, MinCoveredWeightFraction = 0.96m, WarmClimateOnStartup = false }),
            host.Pvgis(), host.Services.GetRequiredService<IClimateContextProvider>(), host.Cache, TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<RegionalSolarBaselineProvider>.Instance);
        var watch = Stopwatch.StartNew();
        var reused = await reuseHost.GetPvBaselineAsync(new RegionalPvRequest(14m, tilt, 180m, PvgisMountingPlaces.Building), None);
        Report("per-sample cache reuse", sink.Skip(before).ToList(), watch.Elapsed.TotalMilliseconds, reused);
        var reuseRequests = sink.Count - before;

        // 3. Only some samples missing (evicted): a later attempt requests exactly those.
        var evicted = RegionalTestSupport.Dataset.Samples.Where(s => s.LocationId is "HCM79-024" or "HCM79-011" or "HCM79-001").ToList();
        foreach (var s in evicted) await host.Cache.RemoveAsync(SampleKey(s, tilt, PvgisMountingPlaces.Free), None);
        var partialHost = new RegionalSolarBaselineProvider(RegionalTestSupport.Runtime(new RegionalBaselineOptions
            { MaxConcurrentPvgisRequests = concurrency, MinCoveredWeightFraction = 0.97m, WarmClimateOnStartup = false }),
            host.Pvgis(), host.Services.GetRequiredService<IClimateContextProvider>(), host.Cache, TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<RegionalSolarBaselineProvider>.Instance);
        before = sink.Count;
        watch.Restart();
        var partial = await partialHost.GetPvBaselineAsync(new RegionalPvRequest(14m, tilt, 180m, PvgisMountingPlaces.Free), None);
        Report("3 samples missing from the cache", sink.Skip(before).ToList(), watch.Elapsed.TotalMilliseconds, partial);
        var partialRequests = sink.Skip(before).Count(a => a.Status == 200);

        // 4. The hourly series of a ray-cast shading simulation (default years), measured on the same client.
        before = sink.Count;
        watch.Restart();
        var hourly = await host.Pvgis().GetHourlySeriesAsync(new PvHourlyRequest(10.7725m, 106.6980m, 5m, 14m, tilt, 180m, PvgisMountingPlaces.Building, 2021, 2023),
            new CancellationTokenSource(TimeSpan.FromSeconds(25)).Token);
        var hourlyAttempts = sink.Skip(before).ToList();
        output.WriteLine($"[hourly seriescalc 2021-2023] {(hourly.Succeeded ? $"succeeded, {hourly.Series!.Records.Count} hours" : $"failed {hourly.Failure!.Code}")} "
                         + $"in {watch.Elapsed.TotalMilliseconds:F0} ms; attempts: {string.Join("; ", hourlyAttempts.Select(a => $"{a.Status?.ToString() ?? a.Error} after {a.Milliseconds:F0} ms"))}");

        Assert.All(new[] { cold.Building, cold.Free }, r => Assert.Equal(RegionalQualities.Complete, r.Baseline?.Coverage.Quality));
        Assert.Equal(RegionalQualities.Complete, reused.Baseline?.Coverage.Quality);
        Assert.Equal(0, reuseRequests);
        Assert.Equal(RegionalQualities.Complete, partial.Baseline?.Coverage.Quality);
        Assert.Equal(3, partialRequests);
        Assert.True(hourly.Succeeded, hourly.Failure?.Code);
    }
}
