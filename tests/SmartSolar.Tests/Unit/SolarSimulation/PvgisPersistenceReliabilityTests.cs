using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SmartSolar.Api.Background;
using SmartSolar.Api.Extensions;
using SmartSolar.Infrastructure.Persistence;
using SmartSolar.Modules.Common.Caching;
using SmartSolar.Modules.SolarSimulation.Energy;
using SmartSolar.Modules.SolarSimulation.Regional;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.ExternalProviders;

namespace SmartSolar.Tests.Unit.SolarSimulation;

/// <summary>
/// Pre-deployment checks of persistent PVGIS caching: the startup warm-up stores regional datasets in the durable store through the production
/// registration; concurrent misses share one computation (no stampede on one instance); an aggregate completed only from stored fallback samples
/// is never stored as fresh (no stale write); a hanging Redis or PostgreSQL bounds every read and never delays a response with a write.
/// Provider data: the REAL recorded PVGIS responses of the shipped dataset, or SYNTHETIC stub bodies.
/// </summary>
public sealed class PvgisPersistenceReliabilityTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly RegionalPvRequest Reference = new(14m, 10m, 180m, PvgisMountingPlaces.Free);
    private static int Samples => RegionalTestSupport.SampleCount;

    private sealed class CountingPv(bool down = false) : IPvEnergyEstimator
    {
        private int _calls;
        public int Calls => _calls;
        public PvEnergySettings Settings { get; } = new("PVGIS", "5.3", "crystSi", true);

        public async Task<PvEnergyResult> EstimateAsync(PvEnergyRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            await Task.Delay(5, cancellationToken);   // a real round trip: concurrent callers overlap
            return down
                ? PvEnergyResult.Fail(ProviderFailureCodes.Unavailable, "PVGIS could not be reached.")
                : await RegionalTestSupport.RealPvHandler()(request, cancellationToken);
        }

        public Task<PvHourlyResult> GetHourlySeriesAsync(PvHourlyRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>Reads and / or writes that never complete and ignore cancellation (the worst case of a stuck connection).</summary>
    private sealed class HangingStore(bool reads, bool writes) : IPvgisDatasetStore
    {
        public Task<PvgisDataset?> FindAsync(string cacheKey, CancellationToken cancellationToken)
            => reads ? new TaskCompletionSource<PvgisDataset?>().Task : Task.FromResult<PvgisDataset?>(null);

        public Task SaveAsync(PvgisDataset dataset, CancellationToken cancellationToken) => writes ? new TaskCompletionSource().Task : Task.CompletedTask;
    }

    private sealed class HangingCache : ICacheStore
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) => new TaskCompletionSource<T?>().Task;
        public Task SetAsync<T>(string key, T value, TimeSpan expiration, CancellationToken cancellationToken = default) => new TaskCompletionSource().Task;
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => new TaskCompletionSource().Task;
    }

    // ================================================================== startup warm-up and production wiring

    [Fact]
    public async Task The_startup_warm_up_through_the_production_registration_stores_the_preloaded_regional_datasets_durably()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SolarSimulation:RegionalBaseline:WarmClimateOnStartup"] = "false",
            ["SolarSimulation:RegionalBaseline:SampleRecoveryDelayMilliseconds"] = "1",
            ["SolarSimulation:RegionalBaseline:PreloadPvConfigurations:0:SystemLossPercent"] = "14",
            ["SolarSimulation:RegionalBaseline:PreloadPvConfigurations:0:TiltDegree"] = "10",
            ["SolarSimulation:RegionalBaseline:PreloadPvConfigurations:0:CompassAzimuthDegree"] = "180",
            ["SolarSimulation:RegionalBaseline:PreloadPvConfigurations:0:MountingPlace"] = "building",
            ["SolarSimulation:RegionalBaseline:PreloadPvConfigurations:1:SystemLossPercent"] = "14",
            ["SolarSimulation:RegionalBaseline:PreloadPvConfigurations:1:TiltDegree"] = "10",
            ["SolarSimulation:RegionalBaseline:PreloadPvConfigurations:1:CompassAzimuthDegree"] = "180",
            ["SolarSimulation:RegionalBaseline:PreloadPvConfigurations:1:MountingPlace"] = "free",
        }).Build();
        var store = new FakePvgisDatasetStore();
        var cache = new FakeCacheStore();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IPvgisDatasetStore>(store);   // registered exactly like AddInfrastructure registers the PostgreSQL store
        services.AddSingleton<ICacheStore>(cache);
        services.AddScoped<IPvEnergyEstimator>(_ => new FakePvEnergyEstimator { Handler = RegionalTestSupport.RealPvHandler() });
        services.AddScoped<IClimateContextProvider>(_ => new FakeClimateContextProvider());
        services.AddSolarSimulationModule(configuration);
        await using var provider = services.BuildServiceProvider();
        var warmUp = Assert.Single(provider.GetServices<IHostedService>().OfType<RegionalClimateWarmupService>());

        await warmUp.StartAsync(None);
        var watch = Stopwatch.StartNew();
        while (store.OfKind(PvgisDatasetKinds.RegionalPv).Count() < 2 && watch.Elapsed < TimeSpan.FromSeconds(60)) await Task.Delay(100);
        await warmUp.StopAsync(None);

        var rows = store.OfKind(PvgisDatasetKinds.RegionalPv).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.CacheKey.EndsWith(":building:0.95", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.CacheKey.EndsWith(":free:0.95", StringComparison.Ordinal));
        Assert.All(rows, r => Assert.True(cache.Contains(r.CacheKey)));   // and in Redis
        Assert.All(rows, r => Assert.True(RegionalBaselineValidation.IsCompletePv(
            PersistentDatasetCache.Read<RegionalPvBaseline>(r, r.CacheKey, r.Kind, _ => true)!, RegionalTestSupport.Dataset, 1m)));
    }

    [Fact]
    public void The_application_container_registers_the_PostgreSQL_dataset_store_as_a_singleton()
    {
        using var factory = new AuthApiFactory();
        using var scope = factory.Services.CreateScope();
        var store = Assert.IsType<PvgisDatasetSnapshotStore>(scope.ServiceProvider.GetRequiredService<IPvgisDatasetStore>());
        Assert.Same(store, factory.Services.GetRequiredService<IPvgisDatasetStore>());
        // (The test factory replaces the PVGIS client with a fake; the production client registration with a DI-registered store is exercised by
        // ProviderTestHost in PvgisPersistentCacheTests.)
        Assert.IsType<RegionalSolarBaselineProvider>(scope.ServiceProvider.GetRequiredService<IRegionalSolarBaselineProvider>());
    }

    // ================================================================== concurrency

    [Fact]
    public async Task Concurrent_cache_misses_share_one_computation_and_one_stored_write()
    {
        var store = new FakePvgisDatasetStore();
        var cache = new FakeCacheStore();
        var runtime = RegionalTestSupport.Runtime();
        var pv = new CountingPv();

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            RegionalTestSupport.Provider(pv, new FakeClimateContextProvider(), cache, runtime, store: store).GetPvBaselineAsync(Reference, None)));

        Assert.All(results, r => Assert.True(r.Succeeded, r.Failure?.Message));
        Assert.Equal(Samples, pv.Calls);   // one PVGIS request per sample, not 20 × 26
        Assert.Equal(1, store.Saves);
        Assert.Single(results.Select(r => r.Baseline!.AnnualSpecificYieldKwhPerKwp).Distinct());
    }

    [Fact]
    public async Task Concurrent_misses_during_an_outage_share_one_attempt_and_all_get_the_last_valid_aggregate_unchanged()
    {
        var store = new FakePvgisDatasetStore();
        var stored = await RegionalTestSupport.Provider(new CountingPv(), new FakeClimateContextProvider(), store: store).GetPvBaselineAsync(Reference, None);
        store.AgeAll(TimeSpan.FromHours(200));
        var row = Assert.Single(store.Rows.Values);
        var cache = new FakeCacheStore();
        var runtime = RegionalTestSupport.Runtime();
        var pv = new CountingPv(down: true);

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            RegionalTestSupport.Provider(pv, new FakeClimateContextProvider(), cache, runtime, store: store).GetPvBaselineAsync(Reference, None)));

        Assert.All(results, r => Assert.Equal(stored.Baseline!.Monthly, r.Baseline!.Monthly));
        Assert.Equal(Samples, pv.Calls);
        Assert.Same(row, Assert.Single(store.Rows.Values));
    }

    // ================================================================== stale writes

    [Fact]
    public async Task An_aggregate_completed_only_from_stored_fallback_samples_is_kept_as_stale_never_as_fresh_and_a_fresh_result_replaces_it()
    {
        var store = new FakePvgisDatasetStore();
        var up = new StubHttpMessageHandler().Always(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse());
        var online = await RegionalTestSupport.Provider(ProviderTestHost.Pvgis(up, new FakeCacheStore(), store), new FakeClimateContextProvider(), store: store)
            .GetPvBaselineAsync(Reference, None);
        Assert.True(online.Succeeded);
        Assert.Equal(Samples, store.OfKind(PvgisDatasetKinds.Pvcalc).Count());
        var aggregateKey = Assert.Single(store.OfKind(PvgisDatasetKinds.RegionalPv)).CacheKey;
        store.Rows.TryRemove(aggregateKey, out _);
        store.AgeAll(TimeSpan.FromHours(200));
        var samples = store.Rows.ToDictionary(r => r.Key, r => r.Value);

        var cache = new FakeCacheStore();
        var down = new StubHttpMessageHandler().Always(HttpStatusCode.ServiceUnavailable, "{}");
        var offline = await RegionalTestSupport.Provider(ProviderTestHost.Pvgis(down, new FakeCacheStore(), store), new FakeClimateContextProvider(), cache,
            store: store).GetPvBaselineAsync(Reference, None);

        Assert.True(offline.Succeeded, offline.Failure?.Message);
        Assert.Equal(online.Baseline!.Monthly, offline.Baseline!.Monthly);
        var kept = store.Rows[aggregateKey];                                                         // kept as the last valid aggregate...
        Assert.True(kept.StoredAt <= DateTimeOffset.UtcNow - TimeSpan.FromHours(new RegionalBaselineOptions().CacheHours));   // ...already stale
        Assert.All(samples, s => Assert.Same(s.Value, store.Rows[s.Key]));                           // stored samples untouched
        Assert.Equal(PersistentDatasetCache.FallbackCacheDuration, cache.ExpirationOf(aggregateKey)); // kept in Redis only briefly

        // PVGIS back: being stale, the aggregate is recomputed from fresh responses and replaced.
        var again = await RegionalTestSupport.Provider(ProviderTestHost.Pvgis(up, new FakeCacheStore(), store), new FakeClimateContextProvider(), store: store)
            .GetPvBaselineAsync(Reference, None);
        Assert.True(again.Succeeded);
        Assert.True(store.Rows[aggregateKey].StoredAt > DateTimeOffset.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public async Task A_valid_Redis_hit_missing_from_the_store_is_copied_there_once_and_never_replaces_a_stored_row()
    {
        var store = new FakePvgisDatasetStore();
        var cache = new FakeCacheStore();
        var request = new PvEnergyRequest(10.7769m, 106.7008m, 26.4m, 14m, 12.5m, 90m, PvgisMountingPlaces.Building);
        // An entry cached before the store existed (as the API in production has today).
        var seeded = PvgisV53ClientTests.SyntheticResponse();
        await ProviderTestHost.Pvgis(new StubHttpMessageHandler().Enqueue(HttpStatusCode.OK, seeded), cache).EstimateAsync(request, None);
        Assert.Empty(store.Rows);

        var stub = new StubHttpMessageHandler().Always(HttpStatusCode.ServiceUnavailable, "{}");
        var hit = await ProviderTestHost.Pvgis(stub, cache, store).EstimateAsync(request, None);
        Assert.True(hit.Succeeded);
        Assert.Empty(stub.Requests);
        var row = Assert.Single(store.Rows.Values);
        Assert.Equal(PvgisDatasetKinds.Pvcalc, row.Kind);

        await ProviderTestHost.Pvgis(stub, cache, store).EstimateAsync(request, None);
        Assert.Same(row, Assert.Single(store.Rows.Values));
        Assert.Equal(1, store.Saves);
    }

    // ================================================================== bounded reads, writes off the request path

    [Theory]
    [InlineData("redis-hangs")]
    [InlineData("store-reads-hang")]
    [InlineData("both-hang")]
    public async Task A_hanging_Redis_or_PostgreSQL_read_is_a_bounded_miss(string mode)
    {
        ICacheStore cache = mode is "redis-hangs" or "both-hang" ? new HangingCache() : new FakeCacheStore();
        IPvgisDatasetStore store = new HangingStore(reads: mode is "store-reads-hang" or "both-hang", writes: false);
        var bound = PersistentDatasetCache.ReadTimeout * 2 + TimeSpan.FromSeconds(3);

        var watch = Stopwatch.StartNew();
        var regional = await new RegionalSolarBaselineProvider(RegionalTestSupport.Runtime(), new CountingPv(), new FakeClimateContextProvider(), cache,
            TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<RegionalSolarBaselineProvider>.Instance, null, store)
            .GetPvBaselineAsync(Reference, None);
        Assert.True(regional.Succeeded, regional.Failure?.Message);
        Assert.True(watch.Elapsed < bound, $"regional took {watch.Elapsed}");

        watch.Restart();
        var client = ProviderTestHost.Pvgis(new StubHttpMessageHandler().Always(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse()), cache, store);
        var estimate = await client.EstimateAsync(new PvEnergyRequest(10.7769m, 106.7008m, 26.4m, 14m, 12m, 90m, PvgisMountingPlaces.Building), None);
        Assert.True(estimate.Succeeded, estimate.Failure?.Message);
        Assert.True(watch.Elapsed < bound, $"client took {watch.Elapsed}");
    }

    [Fact]
    public async Task A_hanging_Redis_or_PostgreSQL_write_never_delays_the_response()
    {
        var store = new HangingStore(reads: false, writes: true);
        var watch = Stopwatch.StartNew();
        var client = ProviderTestHost.Pvgis(new StubHttpMessageHandler().Always(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse()), new HangingCache(), store);
        // The client's own read of the hanging Redis is bounded (ReadTimeout); the writes after the PVGIS answer do not add to it.
        var estimate = await client.EstimateAsync(new PvEnergyRequest(10.7769m, 106.7008m, 26.4m, 14m, 12m, 90m, PvgisMountingPlaces.Building), None);

        Assert.True(estimate.Succeeded);
        Assert.True(watch.Elapsed < PersistentDatasetCache.ReadTimeout + TimeSpan.FromSeconds(2), $"took {watch.Elapsed}");
    }
}
