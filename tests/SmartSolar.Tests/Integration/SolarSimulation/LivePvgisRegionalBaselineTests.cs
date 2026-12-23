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

    private static Host Create(int maxConcurrentPvgis, IPvgisDatasetStore? store = null, string? pvgisBaseUrl = null)
    {
        var attempts = new ConcurrentQueue<Attempt>();
        var services = new ServiceCollection();
        // Production defaults of every provider option; SMARTSOLAR_LIVE_CFG_Providers__Pvgis__<Option> overrides one for an experiment.
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables("SMARTSOLAR_LIVE_CFG_")
            .AddInMemoryCollection(pvgisBaseUrl is null ? [] : new Dictionary<string, string?> { [$"{PvgisOptions.SectionName}:BaseUrl"] = pvgisBaseUrl })
            .Build();
        services.AddLogging();
        if (store is not null) services.AddSingleton(store);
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

    /// <summary>
    /// Controlled live check of persistent caching: REAL PVGIS answers a flush simulation's two regional baselines (2 × 26 PVcalc) and one hourly
    /// series; every response is stored. A second process with an empty shared cache, the stored data past its freshness and PVGIS unreachable
    /// (nothing listens on the configured address) then reproduces exactly the same baselines and series from the store.
    /// </summary>
    [LiveProviderFact]
    public async Task Live_PVGIS_responses_are_stored_and_reproduce_identical_results_when_PVGIS_is_unreachable()
    {
        var store = new FakePvgisDatasetStore();
        var tilt = 10m + DateTimeOffset.UtcNow.Second % 7;
        var hourlyRequest = new PvHourlyRequest(10.7769m, 106.7008m, 5.5m, 14m, tilt, 180m, PvgisMountingPlaces.Building, 2023, 2023);

        (RegionalPvResult Building, RegionalPvResult Free, double WallMs) online;
        PvHourlyResult onlineHourly;
        await using (var host = Create(new RegionalBaselineOptions().MaxConcurrentPvgisRequests, store))
        {
            online = await FlushSimulationAsync(host, tilt);
            onlineHourly = await host.Pvgis().GetHourlySeriesAsync(hourlyRequest, None);
            Report($"online, tilt {tilt}", host.Attempts.ToList(), online.WallMs, online.Building, online.Free);
        }
        Assert.Equal(RegionalQualities.Complete, online.Building.Baseline?.Coverage.Quality);
        Assert.Equal(RegionalQualities.Complete, online.Free.Baseline?.Coverage.Quality);
        Assert.True(onlineHourly.Succeeded, onlineHourly.Failure?.Code);
        Assert.Equal(2 * RegionalTestSupport.SampleCount, store.OfKind(PvgisDatasetKinds.Pvcalc).Count());
        Assert.Single(store.OfKind(PvgisDatasetKinds.Hourly));

        store.AgeAll(TimeSpan.FromHours(200));
        await using var offlineHost = Create(new RegionalBaselineOptions().MaxConcurrentPvgisRequests, store, "https://127.0.0.1:9/");
        var offline = await FlushSimulationAsync(offlineHost, tilt);
        var offlineHourly = await offlineHost.Pvgis().GetHourlySeriesAsync(hourlyRequest, None);
        Report("offline (PVGIS unreachable)", offlineHost.Attempts.ToList(), offline.WallMs, offline.Building, offline.Free);

        Assert.NotEmpty(offlineHost.Attempts);
        Assert.DoesNotContain(offlineHost.Attempts, a => a.Status == 200);
        Assert.Equal(online.Building.Baseline!.Monthly, offline.Building.Baseline!.Monthly);
        Assert.Equal(online.Free.Baseline!.Monthly, offline.Free.Baseline!.Monthly);
        Assert.Equal(online.Building.Baseline.AnnualSpecificYieldKwhPerKwp, offline.Building.Baseline.AnnualSpecificYieldKwhPerKwp);
        Assert.True(offlineHourly.Succeeded, offlineHourly.Failure?.Code);
        Assert.True(offlineHourly.FromStoredFallback);
        Assert.Equal(onlineHourly.Series!.Records, offlineHourly.Series!.Records);
        output.WriteLine($"offline: building {Math.Round(offline.Building.Baseline.AnnualSpecificYieldKwhPerKwp, 3)} / free "
                         + $"{Math.Round(offline.Free.Baseline.AnnualSpecificYieldKwhPerKwp, 3)} kWh/kWp, hourly rows {offlineHourly.Series.Records.Count}");
    }

    /// <summary>
    /// Controlled live check of the outage path against the REAL PVGIS endpoint: the store holds the recorded REAL responses of the 26 samples
    /// (1 kWp, 10°, south, 14 %, free) and one SYNTHETIC hourly series, past their freshness. While PVGIS cannot answer (on 2026-12-23 every
    /// API call is redirected to a maintenance page), the baseline and the series come from the store with exactly the stored numbers; when PVGIS
    /// answers, they come from PVGIS.
    /// </summary>
    [LiveProviderFact]
    public async Task Live_PVGIS_outage_is_answered_from_the_stored_responses_with_identical_numbers()
    {
        var store = new FakePvgisDatasetStore();
        var stale = DateTimeOffset.UtcNow.AddHours(-200);
        foreach (var s in RegionalTestSupport.RealResponses)
        {
            var estimate = s.Pvgis with { Provider = s.Pvgis.Provider with { MountingPlace = PvgisMountingPlaces.Free } };
            var key = SampleKey(RegionalTestSupport.Dataset.Samples.Single(x => x.LocationId == s.LocationId), 10m, PvgisMountingPlaces.Free);
            store.Rows[key] = PersistentDatasetCache.Create(key, PvgisDatasetKinds.Pvcalc, estimate, stale);
        }
        var hourlyRequest = new PvHourlyRequest(10.7769m, 106.7008m, 5.5m, 14m, 10m, 180m, PvgisMountingPlaces.Building, 2023, 2023);
        var series = FakePvEnergyEstimator.SyntheticHourly(hourlyRequest).Series!;
        var hourlyKey = "solar:pvgis-hourly:5.3:10.7769:106.7008:5.5:14:10:0:building:crystSi:h1:2023-2023";
        store.Rows[hourlyKey] = PersistentDatasetCache.Create(hourlyKey, PvgisDatasetKinds.Hourly, series, stale);
        var expected = await RegionalTestSupport.Provider(new FakePvEnergyEstimator { Handler = RegionalTestSupport.RealPvHandler() }, new FakeClimateContextProvider())
            .GetPvBaselineAsync(new RegionalPvRequest(14m, 10m, 180m, PvgisMountingPlaces.Free), None);

        await using var host = Create(new RegionalBaselineOptions().MaxConcurrentPvgisRequests, store);
        var watch = Stopwatch.StartNew();
        var result = await host.Provider().GetPvBaselineAsync(new RegionalPvRequest(14m, 10m, 180m, PvgisMountingPlaces.Free), None);
        var hourly = await host.Pvgis().GetHourlySeriesAsync(hourlyRequest, None);
        Report("live, stored responses past freshness", host.Attempts.ToList(), watch.Elapsed.TotalMilliseconds, result);
        output.WriteLine($"    hourly: {(hourly.Succeeded ? $"{hourly.Series!.Records.Count} rows, from store: {hourly.FromStoredFallback}" : hourly.Failure!.Code)}");

        Assert.NotEmpty(host.Attempts);   // PVGIS was asked first (stale data)
        Assert.True(result.Succeeded, result.Failure?.Message);
        Assert.Equal(RegionalQualities.Complete, result.Baseline!.Coverage.Quality);
        Assert.True(hourly.Succeeded, hourly.Failure?.Code);
        if (hourly.FromStoredFallback)
        {
            Assert.Equal(expected.Baseline!.Monthly, result.Baseline.Monthly);
            Assert.Equal(expected.Baseline.AnnualSpecificYieldKwhPerKwp, result.Baseline.AnnualSpecificYieldKwhPerKwp);
            Assert.Equal(series.Records, hourly.Series!.Records);
            Assert.All(store.Rows.Values.Where(r => r.Kind != PvgisDatasetKinds.RegionalPv), r => Assert.Equal(stale, r.StoredAt));   // never replaced
        }
    }
}
