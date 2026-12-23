using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using SmartSolar.Infrastructure.Persistence;
using SmartSolar.Modules.Common.Caching;
using SmartSolar.Modules.SolarSimulation.Energy;
using SmartSolar.Modules.SolarSimulation.Regional;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.ExternalProviders;
using SmartSolar.Tools.PvgisSnapshotBackfill;
using StackExchange.Redis;
using Xunit.Abstractions;

namespace SmartSolar.Tests.Integration.SolarSimulation;

public sealed class RedisPostgresFactAttribute : FactAttribute
{
    public const string RedisVariable = "SMARTSOLAR_TEST_REDIS";

    public RedisPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable))
            || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RedisVariable)))
            Skip = $"Set {PostgresFactAttribute.Variable} and {RedisVariable} (disposable local PostgreSQL and Redis) to run.";
    }
}

/// <summary>
/// The one-time Redis → PostgreSQL backfill (tools/pvgis-snapshot-backfill) against a real local Redis and PostgreSQL, with entries written
/// exactly as the API writes them (its ICacheStore / IDistributedCache registration): exact keys, cached bytes and original freshness are kept,
/// only valid entries the API would read are imported, newer stored rows are never replaced, Redis is only read, and the API then serves the
/// imported rows when PVGIS fails.
/// </summary>
public sealed class PvgisSnapshotBackfillTests(ITestOutputHelper output)
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Week = TimeSpan.FromHours(168);

    private const string SeriesBody =
        "{\"inputs\":{\"meteo_data\":{\"radiation_db\":\"PVGIS-SARAH3\",\"meteo_db\":\"ERA5\",\"year_min\":2023,\"year_max\":2023}},\"outputs\":{\"hourly\":["
        + "{\"time\":\"20230101:0010\",\"P\":1200.5,\"Gb(i)\":500.0,\"Gd(i)\":120.0,\"Gr(i)\":5.0,\"H_sun\":20.5,\"T2m\":24.0,\"WS10m\":1.0,\"Int\":0.0},"
        + "{\"time\":\"20230101:1310\",\"P\":0.0,\"Gb(i)\":0.0,\"Gd(i)\":0.0,\"Gr(i)\":0.0,\"H_sun\":0.0,\"T2m\":22.0,\"WS10m\":1.0,\"Int\":0.0}]},\"meta\":{}}";

    [RedisPostgresFact]
    public async Task Valid_cached_datasets_are_copied_exactly_with_their_original_freshness_and_never_replace_newer_rows()
    {
        var redisConnection = Environment.GetEnvironmentVariable(RedisPostgresFactAttribute.RedisVariable)!;
        Assert.True(redisConnection.StartsWith("127.0.0.1:") || redisConnection.StartsWith("localhost:"), "Refusing a non-local Redis.");
        await using var pg = await PostgresTestDatabase.CreateAsync();
        var prefix = $"backfill-test-{Guid.NewGuid():N}:";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = pg.ConnectionString,
            ["Redis:Enabled"] = "true", ["Redis:ConnectionString"] = redisConnection, ["Redis:InstanceName"] = prefix,
            ["RabbitMq:Enabled"] = "false", ["Email:Enabled"] = "false",
        }).Build();
        await using var services = BackfillHost.Build(configuration);
        var cache = services.GetRequiredService<ICacheStore>();
        var store = (PvgisDatasetSnapshotStore)services.GetRequiredService<IPvgisDatasetStore>();
        var redis = services.GetRequiredService<IConnectionMultiplexer>();
        var runtime = RegionalTestSupport.Runtime();
        var backfill = BackfillHost.Create(services, configuration, AppContext.BaseDirectory, runtime);
        try
        {
            // ---- What the API cached in Redis (API code, key and serialization), at known ages.
            // The configuration the real PVGIS sample responses of the fixture were recorded with (1 kWp, 14 %, 10°, south, free).
            var regionalRequest = new RegionalPvRequest(14m, 10m, 180m, PvgisMountingPlaces.Free);
            var memory = new FakeCacheStore();
            var online = await RegionalTestSupport.Provider(new FakePvEnergyEstimator { Handler = RegionalTestSupport.RealPvHandler() },
                new FakeClimateContextProvider(), memory, runtime: runtime).GetPvBaselineAsync(regionalRequest, None);
            Assert.True(online.Succeeded);
            var regionalKey = memory.Sets.Single(k => k.StartsWith("solar:regional-pv:"));
            await cache.SetAsync(regionalKey, online.Baseline!, Week - TimeSpan.FromHours(40));                                   // 40 h old
            var otherManifestKey = regionalKey.Replace(":" + RegionalTestSupport.Dataset.ManifestSha256[..16] + ":", ":0123456789abcdef:");
            await cache.SetAsync(otherManifestKey, online.Baseline!, Week);                                                       // not read by this API

            async Task<(string Key, PvEnergyEstimate Value)> Pvcalc(decimal tilt)
            {
                var m = new FakeCacheStore();
                var r = await ProviderTestHost.Pvgis(new StubHttpMessageHandler().Enqueue(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse()), m)
                    .EstimateAsync(new PvEnergyRequest(10.7769m, 106.7008m, 26.4m, 14m, tilt, 90m, PvgisMountingPlaces.Building), None);
                return (m.Sets.Single(), r.Estimate!);
            }
            var fresh = await Pvcalc(12.5m);
            await cache.SetAsync(fresh.Key, fresh.Value, Week - TimeSpan.FromHours(100));                                         // 100 h old
            var newerStored = await Pvcalc(20m);
            await cache.SetAsync(newerStored.Key, newerStored.Value, Week - TimeSpan.FromHours(50));
            var newerRowAt = DateTimeOffset.UtcNow.AddHours(-1);
            await store.SaveAsync(PersistentDatasetCache.Create(newerStored.Key, PvgisDatasetKinds.Pvcalc, newerStored.Value, newerRowAt), None);
            var olderStored = await Pvcalc(25m);
            await cache.SetAsync(olderStored.Key, olderStored.Value, Week - TimeSpan.FromHours(10));
            await store.SaveAsync(PersistentDatasetCache.Create(olderStored.Key, PvgisDatasetKinds.Pvcalc, olderStored.Value, DateTimeOffset.UtcNow.AddHours(-300)), None);
            var incomplete = await Pvcalc(30m);
            await cache.SetAsync(incomplete.Key, incomplete.Value with { Monthly = incomplete.Value.Monthly.Take(11).ToList() }, Week);
            var mismatched = await Pvcalc(35m);
            await cache.SetAsync(mismatched.Key, fresh.Value, Week);                                                              // tilt 12.5 under tilt 35
            var otherVersionKey = fresh.Key.Replace("solar:pvgis:5.3:", "solar:pvgis:5.2:");
            await cache.SetAsync(otherVersionKey, fresh.Value, Week);
            var slidingKey = fresh.Key.Replace(":12.5:", ":40:");
            await services.GetRequiredService<IDistributedCache>().SetStringAsync(slidingKey, JsonSerializer.Serialize(fresh.Value),
                new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromHours(1) });

            var hourlyMemory = new FakeCacheStore();
            var hourlyRequest = new PvHourlyRequest(10.7769m, 106.7008m, 5.5m, 14m, 10m, 180m, PvgisMountingPlaces.Building, 2023, 2023);
            var hourly = await ProviderTestHost.Pvgis(new StubHttpMessageHandler().Enqueue(HttpStatusCode.OK, SeriesBody), hourlyMemory)
                .GetHourlySeriesAsync(hourlyRequest, None);
            Assert.True(hourly.Succeeded, hourly.Failure?.Message);
            var hourlyKey = hourlyMemory.Sets.Single();
            await cache.SetAsync(hourlyKey, hourly.Series!, Week - TimeSpan.FromHours(5));
            var seededAt = DateTimeOffset.UtcNow;
            var importable = new[] { regionalKey, fresh.Key, olderStored.Key, hourlyKey };
            var ttlBefore = await TtlsAsync(redis, prefix);

            // ---- Dry run: nothing written.
            var dry = await backfill.RunAsync(apply: false, None);
            Print(dry);
            Assert.Equal(10, dry.Entries.Count);
            Assert.Equal(importable.Order(), dry.Entries.Where(e => e.Action == BackfillActions.WouldImport).Select(e => e.CacheKey).Order());
            Assert.Equal(BackfillActions.KeptStoredRow, Action(dry, newerStored.Key));
            Assert.Equal(BackfillActions.SkippedInvalid, Action(dry, incomplete.Key));
            Assert.Equal(BackfillActions.SkippedInvalid, Action(dry, mismatched.Key));
            Assert.Equal(BackfillActions.SkippedNotReadByThisApi, Action(dry, otherVersionKey));
            Assert.Equal(BackfillActions.SkippedNotReadByThisApi, Action(dry, otherManifestKey));
            Assert.Equal(BackfillActions.SkippedUnsupported, Action(dry, slidingKey));
            Assert.Equal(new Dictionary<string, int> { [PvgisDatasetKinds.Pvcalc] = 2 }, dry.StoredRowsByKind);

            // ---- Apply.
            var applied = await backfill.RunAsync(apply: true, None);
            Print(applied);
            Assert.False(applied.Failed);
            Assert.Equal(importable.Order(), applied.Entries.Where(e => e.Action == BackfillActions.Imported).Select(e => e.CacheKey).Order());
            Assert.Equal(new Dictionary<string, int> { [PvgisDatasetKinds.RegionalPv] = 1, [PvgisDatasetKinds.Pvcalc] = 3, [PvgisDatasetKinds.Hourly] = 1 },
                applied.StoredRowsByKind);
            foreach (var (key, age) in new[] { (regionalKey, 40), (fresh.Key, 100), (olderStored.Key, 10), (hourlyKey, 5) })
            {
                var row = (await store.FindAsync(key, None))!;
                var cached = (string)(await redis.GetDatabase().HashGetAsync(prefix + key, "data"))!;
                Assert.Equal(cached, row.PayloadJson);                                                       // exact cached bytes
                Assert.InRange(row.StoredAt, seededAt.AddHours(-age).AddSeconds(-30), seededAt.AddHours(-age).AddSeconds(1));   // original freshness
            }
            Assert.Equal(TruncateToMicroseconds(newerRowAt), (await store.FindAsync(newerStored.Key, None))!.StoredAt);   // newer row kept
            foreach (var key in new[] { incomplete.Key, mismatched.Key, otherVersionKey, otherManifestKey, slidingKey })
                Assert.Null(await store.FindAsync(key, None));

            // ---- Idempotent: a second run imports nothing.
            var again = await backfill.RunAsync(apply: true, None);
            Assert.DoesNotContain(again.Entries, e => e.Action is BackfillActions.Imported or BackfillActions.WouldImport);
            Assert.All(importable, k => Assert.Equal(BackfillActions.KeptStoredRow, Action(again, k)));

            // ---- Redis only read: same keys, no expiry extended (sliding one included).
            var ttlAfter = await TtlsAsync(redis, prefix);
            Assert.Equal(ttlBefore.Keys.Order(), ttlAfter.Keys.Order());
            Assert.All(ttlAfter, t => Assert.True(t.Value <= ttlBefore[t.Key], t.Key));

            // ---- The API serves the imported rows when PVGIS fails and the cache is empty, with identical numbers.
            var down = new StubHttpMessageHandler().Always(HttpStatusCode.ServiceUnavailable, "{}");
            var served = await ProviderTestHost.Pvgis(down, new FakeCacheStore(), store)
                .EstimateAsync(new PvEnergyRequest(10.7769m, 106.7008m, 26.4m, 14m, 12.5m, 90m, PvgisMountingPlaces.Building), None);
            Assert.True(served.Succeeded);
            Assert.Equal(JsonSerializer.Serialize(fresh.Value), JsonSerializer.Serialize(served.Estimate));
            var servedHourly = await ProviderTestHost.Pvgis(down, new FakeCacheStore(), store).GetHourlySeriesAsync(hourlyRequest, None);
            Assert.True(servedHourly.Succeeded);
            Assert.Equal(hourly.Series!.Records, servedHourly.Series!.Records);
            var failing = new FakePvEnergyEstimator { Handler = (_, _) => Task.FromResult(PvEnergyResult.Fail(ProviderFailureCodes.Unavailable, "down")) };
            var regional = await RegionalTestSupport.Provider(failing, new FakeClimateContextProvider(), new FakeCacheStore(), runtime: runtime, store: store)
                .GetPvBaselineAsync(regionalRequest, None);
            Assert.True(regional.Succeeded, regional.Failure?.Message);
            Assert.Equal(online.Baseline.Monthly, regional.Baseline!.Monthly);
            Assert.Equal(online.Baseline.AnnualSpecificYieldKwhPerKwp, regional.Baseline.AnnualSpecificYieldKwhPerKwp);
        }
        finally
        {
            var server = redis.GetServer(redis.GetEndPoints()[0]);
            await foreach (var key in server.KeysAsync(pattern: prefix + "*")) await redis.GetDatabase().KeyDeleteAsync(key);
            NpgsqlConnection.ClearAllPools();
        }
    }

    private void Print(BackfillReport report)
    {
        using var writer = new StringWriter();
        BackfillHost.Print(report, writer);
        output.WriteLine(writer.ToString());
    }

    private static string Action(BackfillReport report, string key) => report.Entries.Single(e => e.CacheKey == key).Action;

    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value) => new(value.UtcTicks - value.UtcTicks % 10, TimeSpan.Zero);

    private static async Task<Dictionary<string, TimeSpan>> TtlsAsync(IConnectionMultiplexer redis, string prefix)
    {
        var server = redis.GetServer(redis.GetEndPoints()[0]);
        var result = new Dictionary<string, TimeSpan>();
        await foreach (var key in server.KeysAsync(pattern: prefix + "*"))
            result[(string)key!] = await redis.GetDatabase().KeyTimeToLiveAsync(key) ?? TimeSpan.MaxValue;
        return result;
    }
}
