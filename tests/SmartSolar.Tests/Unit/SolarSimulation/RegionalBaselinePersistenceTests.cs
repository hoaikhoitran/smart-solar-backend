using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SmartSolar.Infrastructure.Persistence;
using SmartSolar.Modules.SolarSimulation.Energy;
using SmartSolar.Modules.SolarSimulation.Entities;
using SmartSolar.Modules.SolarSimulation.Regional;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Unit.SolarSimulation;

/// <summary>
/// Durable complete regional PVGIS aggregates (kind REGIONAL_PV): stored only when COMPLETE, served while fresh after a shared-cache loss,
/// refreshed from PVGIS when stale, and served (last valid) when PVGIS fails or the caller's budget ends; a dataset that fails validation is
/// ignored and the coverage threshold still applies. Provider data: the REAL recorded PVGIS responses of the shipped dataset.
/// </summary>
public sealed class RegionalBaselinePersistenceTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static RegionalDataset Dataset => RegionalTestSupport.Dataset;
    private static readonly RegionalPvRequest Reference = new(14m, 10m, 180m, PvgisMountingPlaces.Free);
    private static RegionalSample ConDao => Dataset.Samples.Single(s => s.Latitude < 9m);
    private static RegionalSample Heavy => Dataset.Samples.Single(s => s.LocationId == "HCM79-024");
    private static readonly TimeSpan Stale = TimeSpan.FromHours(200);   // beyond the 168 h freshness (CacheHours)

    private sealed class CountingPv(Func<RegionalSample, int, PvEnergyResult?>? fail = null, bool hang = false, decimal scale = 1m) : IPvEnergyEstimator
    {
        private readonly ConcurrentDictionary<string, int> _calls = new();
        public int Calls => _calls.Values.Sum();
        public PvEnergySettings Settings { get; } = new("PVGIS", "5.3", "crystSi", true);

        public async Task<PvEnergyResult> EstimateAsync(PvEnergyRequest request, CancellationToken cancellationToken)
        {
            var sample = Dataset.Samples.Single(s => s.Latitude == request.Latitude && s.Longitude == request.Longitude);
            var n = _calls.AddOrUpdate(sample.LocationId, 1, (_, c) => c + 1);
            if (hang) await Task.Delay(Timeout.Infinite, cancellationToken);
            if (fail?.Invoke(sample, n) is { } failure) return failure;
            var result = await RegionalTestSupport.RealPvHandler()(request, cancellationToken);
            return scale == 1m ? result : PvEnergyResult.Success(result.Estimate! with
            {
                AnnualEnergyKwh = result.Estimate!.AnnualEnergyKwh * scale,
                Monthly = result.Estimate.Monthly.Select(m => m with { EnergyKwh = m.EnergyKwh * scale }).ToList(),
            });
        }

        public Task<PvHourlyResult> GetHourlySeriesAsync(PvHourlyRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static CountingPv Down() => new((_, _) => PvEnergyResult.Fail(ProviderFailureCodes.Unavailable, "PVGIS could not be reached."));

    private static RegionalSolarBaselineProvider Provider(IPvEnergyEstimator pv, IPvgisDatasetStore? store, FakeCacheStore? cache = null)
        => RegionalTestSupport.Provider(pv, new FakeClimateContextProvider(), cache ?? new FakeCacheStore(), store: store);

    private static async Task<(string Key, PvgisDataset Row, RegionalPvBaseline Baseline)> StoredReferenceAsync(FakePvgisDatasetStore store)
    {
        var first = await Provider(new CountingPv(), store).GetPvBaselineAsync(Reference, None);
        Assert.True(first.Succeeded, first.Failure?.Message);
        var row = Assert.Single(store.OfKind(PvgisDatasetKinds.RegionalPv));
        return (row.CacheKey, row, first.Baseline!);
    }

    private static void AssertSameNumbers(RegionalPvBaseline expected, RegionalPvBaseline actual)
    {
        Assert.Equal(expected.Monthly, actual.Monthly);
        Assert.Equal(expected.AnnualSpecificYieldKwhPerKwp, actual.AnnualSpecificYieldKwhPerKwp);
        Assert.Equal(expected.Coverage.SucceededSampleCount, actual.Coverage.SucceededSampleCount);
        Assert.Equal(expected.RadiationDatabases, actual.RadiationDatabases);
    }

    [Fact]
    public async Task A_complete_aggregate_is_stored_and_served_unchanged_after_cache_loss_while_PVGIS_is_down()
    {
        var store = new FakePvgisDatasetStore();
        var (_, _, baseline) = await StoredReferenceAsync(store);

        // A new process (or an evicted / restarted Redis): empty shared cache, PVGIS unreachable, stored aggregate still fresh.
        var pv = Down();
        var cache = new FakeCacheStore();
        var second = await Provider(pv, store, cache).GetPvBaselineAsync(Reference, None);

        Assert.True(second.Succeeded, second.Failure?.Message);
        Assert.Equal(0, pv.Calls);
        AssertSameNumbers(baseline, second.Baseline!);
        Assert.Single(cache.Sets);   // the shared cache is refilled from the stored aggregate
    }

    [Fact]
    public async Task A_stale_aggregate_is_refreshed_from_PVGIS_when_it_answers_and_kept_as_the_fallback_when_it_fails()
    {
        var store = new FakePvgisDatasetStore();
        var (key, _, baseline) = await StoredReferenceAsync(store);
        store.AgeAll(Stale);
        var aged = store.Rows[key];

        // PVGIS down: PVGIS is tried (stale), fails, and the last valid aggregate answers; the stored row is not touched.
        var down = Down();
        var fallback = await Provider(down, store).GetPvBaselineAsync(Reference, None);
        Assert.True(fallback.Succeeded, fallback.Failure?.Message);
        Assert.Equal(Dataset.Samples.Count, down.Calls);
        AssertSameNumbers(baseline, fallback.Baseline!);
        Assert.Same(aged, store.Rows[key]);

        // PVGIS back (with new values): the refreshed complete aggregate replaces the stale one.
        var refreshed = await Provider(new CountingPv(scale: 1.01m), store).GetPvBaselineAsync(Reference, None);
        Assert.True(refreshed.Succeeded);
        Assert.NotEqual(baseline.AnnualSpecificYieldKwhPerKwp, refreshed.Baseline!.AnnualSpecificYieldKwhPerKwp);
        Assert.True(store.Rows[key].StoredAt > aged.StoredAt);
        Assert.Equal(refreshed.Baseline.AnnualSpecificYieldKwhPerKwp,
            PersistentDatasetCache.Read<RegionalPvBaseline>(store.Rows[key], key, PvgisDatasetKinds.RegionalPv, _ => true)!.AnnualSpecificYieldKwhPerKwp);
    }

    [Fact]
    public async Task When_the_callers_budget_ends_before_PVGIS_answers_the_last_valid_aggregate_is_returned()
    {
        var store = new FakePvgisDatasetStore();
        var (_, _, baseline) = await StoredReferenceAsync(store);
        store.AgeAll(Stale);

        using var budget = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var result = await Provider(new CountingPv(hang: true), store).GetPvBaselineAsync(Reference, budget.Token);

        Assert.True(result.Succeeded, result.Failure?.Message);
        AssertSameNumbers(baseline, result.Baseline!);
    }

    [Fact]
    public async Task Without_a_stored_aggregate_a_timeout_or_failure_stays_an_explicit_unavailable_reason()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Provider(new CountingPv(hang: true), new FakePvgisDatasetStore()).GetPvBaselineAsync(Reference, budget.Token));

        var failed = await Provider(Down(), new FakePvgisDatasetStore()).GetPvBaselineAsync(Reference, None);
        Assert.False(failed.Succeeded);
        Assert.Null(failed.Baseline);
        Assert.Equal(RegionalFailureCodes.CoverageInsufficient, failed.Failure!.Code);
    }

    [Fact]
    public async Task When_PVGIS_fails_a_complete_aggregate_stored_meanwhile_by_another_instance_is_used()
    {
        var store = new FakePvgisDatasetStore();
        await StoredReferenceAsync(store);
        store.Finds = 0;
        store.HideForFinds = 1;   // the read before the computation misses; the row is there when PVGIS has failed

        var pv = Down();
        var result = await Provider(pv, store).GetPvBaselineAsync(Reference, None);

        Assert.True(result.Succeeded, result.Failure?.Message);
        Assert.Equal(RegionalQualities.Complete, result.Baseline!.Coverage.Quality);
        Assert.Equal(Dataset.Samples.Count, pv.Calls);
    }

    [Fact]
    public async Task Degraded_and_failed_aggregates_are_never_stored_and_never_replace_a_valid_one()
    {
        var store = new FakePvgisDatasetStore();
        var permanent = PvEnergyResult.Fail(ProviderFailureCodes.ResponseInvalid, "invalid");

        var degraded = await Provider(new CountingPv((s, _) => s.LocationId == ConDao.LocationId ? permanent : null), store).GetPvBaselineAsync(Reference, None);
        Assert.Equal(RegionalQualities.Degraded, degraded.Baseline!.Coverage.Quality);
        var failed = await Provider(new CountingPv((s, _) => s.LocationId == Heavy.LocationId ? permanent : null), store).GetPvBaselineAsync(Reference, None);
        Assert.Equal(RegionalFailureCodes.CoverageInsufficient, failed.Failure!.Code);
        Assert.Equal(0, store.Saves);

        // With a stale valid aggregate stored, a degraded refresh leaves it in place and the complete one answers.
        var (key, _, baseline) = await StoredReferenceAsync(store);
        store.AgeAll(Stale);
        var aged = store.Rows[key];
        var saves = store.Saves;
        var result = await Provider(new CountingPv((s, _) => s.LocationId == ConDao.LocationId ? permanent : null), store).GetPvBaselineAsync(Reference, None);
        Assert.Equal(RegionalQualities.Complete, result.Baseline!.Coverage.Quality);
        AssertSameNumbers(baseline, result.Baseline);
        Assert.Equal(saves, store.Saves);
        Assert.Same(aged, store.Rows[key]);
    }

    public static TheoryData<string> Tampering => new() { "payload", "key", "kind", "degraded" };

    [Theory]
    [MemberData(nameof(Tampering))]
    public async Task A_stored_aggregate_that_fails_validation_is_ignored_and_the_coverage_threshold_still_applies(string tampering)
    {
        var store = new FakePvgisDatasetStore();
        var (key, row, baseline) = await StoredReferenceAsync(store);
        store.Rows[key] = tampering switch
        {
            "payload" => row with { PayloadJson = row.PayloadJson.Replace("\"Month\":1,", "\"Month\":1 ,") },
            "key" => row with { CacheKey = key + ":other" },
            "kind" => row with { Kind = PvgisDatasetKinds.Pvcalc },
            // Internally consistent (hash recomputed) but not complete: never used.
            _ => PersistentDatasetCache.Create(key, PvgisDatasetKinds.RegionalPv, baseline with
            {
                Coverage = baseline.Coverage with { SucceededSampleCount = baseline.Coverage.SampleCount - 1, Quality = RegionalQualities.Degraded,
                    MissingLocationIds = [ConDao.LocationId], CoveredWeightFraction = 1m - ConDao.Weight },
            }, DateTimeOffset.UtcNow),
        };
        Assert.NotEqual(row, store.Rows[key]);

        var result = await Provider(Down(), store).GetPvBaselineAsync(Reference, None);

        Assert.False(result.Succeeded);
        Assert.Equal(RegionalFailureCodes.CoverageInsufficient, result.Failure!.Code);
        Assert.Null(result.Baseline);
    }

    [Fact]
    public async Task Aggregates_of_different_configurations_never_answer_for_each_other()
    {
        var store = new FakePvgisDatasetStore();
        await StoredReferenceAsync(store);

        foreach (var other in new[]
                 {
                     Reference with { TiltDegree = 10.5m }, Reference with { CompassAzimuthDegree = 181m }, Reference with { SystemLossPercent = 14.5m },
                     Reference with { MountingPlace = PvgisMountingPlaces.Building },
                 })
        {
            var result = await Provider(Down(), store).GetPvBaselineAsync(other, None);
            Assert.False(result.Succeeded);
            Assert.Equal(RegionalFailureCodes.CoverageInsufficient, result.Failure!.Code);
        }
        Assert.Single(store.Rows);
    }

    [Fact]
    public async Task A_store_outage_changes_nothing_the_aggregate_is_computed_and_cached_as_before()
    {
        var store = new FakePvgisDatasetStore { Fail = true };
        var cache = new FakeCacheStore();
        var result = await Provider(new CountingPv(), store, cache).GetPvBaselineAsync(Reference, None);

        Assert.True(result.Succeeded, result.Failure?.Message);
        Assert.Equal(RegionalQualities.Complete, result.Baseline!.Coverage.Quality);
        Assert.Single(cache.Sets);
    }

    [Fact]
    public async Task A_Redis_outage_is_answered_from_the_store_without_PVGIS()
    {
        var store = new FakePvgisDatasetStore();
        var (_, _, baseline) = await StoredReferenceAsync(store);

        var pv = Down();
        var result = await Provider(pv, store, new FakeCacheStore { Fail = true }).GetPvBaselineAsync(Reference, None);

        Assert.True(result.Succeeded, result.Failure?.Message);
        Assert.Equal(0, pv.Calls);
        AssertSameNumbers(baseline, result.Baseline!);
    }

    [Fact]
    public async Task Preload_repeats_an_incomplete_attempt_until_the_configuration_is_complete_and_stored()
    {
        var store = new FakePvgisDatasetStore();
        // The heaviest sample is refused on its first request only: attempt 1 is below the threshold, attempt 2 is complete.
        var pv = new CountingPv((s, n) => s.LocationId == Heavy.LocationId && n == 1 ? PvEnergyResult.Fail(ProviderFailureCodes.ResponseInvalid, "invalid") : null);
        var configurations = new List<RegionalPvPreloadConfiguration>
        {
            new() { SystemLossPercent = 14m, TiltDegree = 10m, CompassAzimuthDegree = 180m, MountingPlace = PvgisMountingPlaces.Free },
        };

        var complete = await RegionalBaselinePreloader.PreloadPvAsync(Provider(pv, store), configurations, 3, TimeSpan.FromSeconds(30),
            TimeSpan.FromMilliseconds(1), NullLogger.Instance, None);

        Assert.Equal(1, complete);
        Assert.Single(store.Rows);
        Assert.Equal(2 * Dataset.Samples.Count, pv.Calls);
    }

    [Fact]
    public async Task Preload_reports_a_configuration_that_never_completes_without_storing_anything()
    {
        var store = new FakePvgisDatasetStore();
        var configurations = new List<RegionalPvPreloadConfiguration> { new() { TiltDegree = 10m, CompassAzimuthDegree = 180m } };

        var complete = await RegionalBaselinePreloader.PreloadPvAsync(Provider(Down(), store), configurations, 2, TimeSpan.FromSeconds(30),
            TimeSpan.FromMilliseconds(1), NullLogger.Instance, None);

        Assert.Equal(0, complete);
        Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task The_PostgreSQL_store_compresses_round_trips_and_replaces_a_dataset_by_key()
    {
        await using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(connection).ReplaceService<IModelCustomizer, SqliteCatalogModelCustomizer>());
        await using var provider = services.BuildServiceProvider();
        using (var scope = provider.CreateScope()) await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        var store = new PvgisDatasetSnapshotStore(provider.GetRequiredService<IServiceScopeFactory>());

        var fake = new FakePvgisDatasetStore();
        var (key, row, baseline) = await StoredReferenceAsync(fake);

        await store.SaveAsync(row, None);
        await store.SaveAsync(row with { StoredAt = row.StoredAt.AddHours(1) }, None);
        var loaded = await store.FindAsync(key, None);

        Assert.Equal(row with { StoredAt = row.StoredAt.AddHours(1) }, loaded);
        AssertSameNumbers(baseline, PersistentDatasetCache.Read<RegionalPvBaseline>(loaded, key, PvgisDatasetKinds.RegionalPv, _ => true)!);
        Assert.Null(await store.FindAsync(key + ":missing", None));
        using (var scope = provider.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<PvgisDatasetSnapshot>().SingleAsync();
            Assert.True(stored.Payload.Length < System.Text.Encoding.UTF8.GetByteCount(row.PayloadJson));   // gzip-compressed
        }
    }
}
