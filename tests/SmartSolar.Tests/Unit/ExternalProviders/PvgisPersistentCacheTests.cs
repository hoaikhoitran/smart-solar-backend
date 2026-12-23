using System.Net;
using SmartSolar.Modules.SolarSimulation.Energy;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Unit.ExternalProviders;

/// <summary>
/// Persistent PVGIS caching in the real client (production registration and resilience pipeline, stub HTTP): successful PVcalc and seriescalc
/// responses go to the shared cache (Redis) and the durable store (PostgreSQL) under the complete configuration; a fresh stored response answers a
/// Redis miss or outage; when PVGIS fails, times out or the caller's budget ends, the last valid stored response of the same configuration answers,
/// with exactly the numbers PVGIS returned; without one the failure stays explicit; failures never replace stored data. Values are SYNTHETIC.
/// </summary>
public sealed class PvgisPersistentCacheTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Stale = TimeSpan.FromHours(200);   // beyond Providers:Pvgis:CacheHours (168)

    private static readonly PvEnergyRequest Request = new(10.7769m, 106.7008m, 26.4m, 14m, 12m, 90m, PvgisMountingPlaces.Building);
    private static readonly PvHourlyRequest HourlyRequest = new(10.7769m, 106.7008m, 26.4m, 14m, 12m, 90m, PvgisMountingPlaces.Building, 2021, 2023);

    private static string HourlyBody(string firstPower = "1200.5")
        => "{\"inputs\":{\"meteo_data\":{\"radiation_db\":\"PVGIS-SARAH3\",\"meteo_db\":\"ERA5\",\"year_min\":2021,\"year_max\":2023}},"
           + "\"outputs\":{\"hourly\":["
           + "{\"time\":\"20210101:0010\",\"P\":" + firstPower + ",\"Gb(i)\":500.125,\"Gd(i)\":120.0,\"Gr(i)\":5.0,\"H_sun\":20.5,\"T2m\":24.0,\"WS10m\":1.0,\"Int\":0.0},"
           + "{\"time\":\"20230101:1310\",\"P\":0.0,\"Gb(i)\":0.0,\"Gd(i)\":0.0,\"Gr(i)\":0.0,\"H_sun\":-3.25,\"T2m\":22.0,\"WS10m\":1.0,\"Int\":0.0}]},"
           + "\"meta\":{}}";

    private static void AssertSame(PvEnergyEstimate expected, PvEnergyEstimate actual)
    {
        Assert.Equal((expected.AnnualEnergyKwh, expected.AnnualStdDevKwh, expected.AnnualInPlaneIrradiationKwhPerM2, expected.TotalLossPercent),
            (actual.AnnualEnergyKwh, actual.AnnualStdDevKwh, actual.AnnualInPlaneIrradiationKwhPerM2, actual.TotalLossPercent));
        Assert.Equal(expected.Monthly, actual.Monthly);
        Assert.Equal(expected.Provider, actual.Provider);
    }

    private static void AssertSame(PvHourlySeries expected, PvHourlySeries actual)
    {
        Assert.Equal(expected.Records, actual.Records);
        Assert.Equal(expected.Provider, actual.Provider);
    }

    /// <summary>A client whose first PVcalc (and seriescalc) answered, with the store holding that response.</summary>
    private static async Task<(FakePvgisDatasetStore Store, PvgisDataset Row, PvEnergyEstimate Estimate)> StoredEstimateAsync()
    {
        var store = new FakePvgisDatasetStore();
        var stub = new StubHttpMessageHandler().Enqueue(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse());
        var result = await ProviderTestHost.Pvgis(stub, new FakeCacheStore(), store).EstimateAsync(Request, None);
        Assert.True(result.Succeeded, result.Failure?.Message);
        return (store, Assert.Single(store.OfKind(PvgisDatasetKinds.Pvcalc)), result.Estimate!);
    }

    private static async Task<(FakePvgisDatasetStore Store, PvgisDataset Row, PvHourlySeries Series)> StoredHourlyAsync()
    {
        var store = new FakePvgisDatasetStore();
        var stub = new StubHttpMessageHandler().Enqueue(HttpStatusCode.OK, HourlyBody());
        var result = await ProviderTestHost.Pvgis(stub, new FakeCacheStore(), store).GetHourlySeriesAsync(HourlyRequest, None);
        Assert.True(result.Succeeded, result.Failure?.Message);
        return (store, Assert.Single(store.OfKind(PvgisDatasetKinds.Hourly)), result.Series!);
    }

    private static StubHttpMessageHandler Failing(string mode) => mode switch
    {
        "unavailable" => new StubHttpMessageHandler().Always(HttpStatusCode.ServiceUnavailable, "{}"),
        "rate-limited" => new StubHttpMessageHandler().Always(HttpStatusCode.TooManyRequests, "{}"),
        "reset" => new StubHttpMessageHandler().Respond((_, _) => Task.FromException<HttpResponseMessage>(StubHttpMessageHandler.ConnectionReset())),
        "timeout" => new StubHttpMessageHandler().AlwaysHang(),
        "invalid" => new StubHttpMessageHandler().Always(HttpStatusCode.OK, "{\"outputs\":{}}"),
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    public static TheoryData<string> FailureModes => new() { "unavailable", "rate-limited", "reset", "timeout", "invalid" };

    // ================================================================== PVcalc (monthly energy; the regional samples)

    [Fact]
    public async Task A_successful_response_is_cached_and_stored_under_its_configuration_with_exactly_the_returned_numbers()
    {
        var store = new FakePvgisDatasetStore();
        var cache = new FakeCacheStore();
        var stub = new StubHttpMessageHandler().Enqueue(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse());

        var result = await ProviderTestHost.Pvgis(stub, cache, store).EstimateAsync(Request, None);

        Assert.True(result.Succeeded);
        var row = Assert.Single(store.Rows.Values);
        Assert.Equal(PvgisDatasetKinds.Pvcalc, row.Kind);
        Assert.Equal(Assert.Single(cache.Sets), row.CacheKey);
        Assert.Equal("solar:pvgis:5.3:10.7769:106.7008:26.4:14:12:-90:building:crystSi:h1", row.CacheKey);
        AssertSame(result.Estimate!, PersistentDatasetCache.Read<PvEnergyEstimate>(row, row.CacheKey, row.Kind, PvgisDatasetValidation.IsValidEstimate)!);
        Assert.Equal(3678.0m, result.Estimate!.AnnualEnergyKwh);
        Assert.Equal(312.0m, result.Estimate.Monthly[11].EnergyKwh);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_fresh_stored_response_answers_a_Redis_eviction_or_outage_without_calling_PVGIS(bool redisDown)
    {
        var (store, _, estimate) = await StoredEstimateAsync();
        var stub = Failing("unavailable");
        var cache = new FakeCacheStore { Fail = redisDown };

        var result = await ProviderTestHost.Pvgis(stub, cache, store).EstimateAsync(Request, None);

        Assert.True(result.Succeeded, result.Failure?.Message);
        Assert.Empty(stub.Requests);
        AssertSame(estimate, result.Estimate!);
    }

    [Theory]
    [MemberData(nameof(FailureModes))]
    public async Task When_PVGIS_fails_the_last_valid_stored_response_answers_and_is_never_replaced(string mode)
    {
        var (store, _, estimate) = await StoredEstimateAsync();
        store.AgeAll(Stale);
        var aged = Assert.Single(store.Rows.Values);
        var stub = Failing(mode);

        var result = await ProviderTestHost.Pvgis(stub, new FakeCacheStore(), store).EstimateAsync(Request, None);

        Assert.True(result.Succeeded, result.Failure?.Message);
        Assert.NotEmpty(stub.Requests);   // stale: PVGIS was asked first
        AssertSame(estimate, result.Estimate!);
        Assert.Same(aged, Assert.Single(store.Rows.Values));
    }

    [Fact]
    public async Task When_the_callers_budget_ends_first_the_last_valid_stored_response_answers_and_without_one_the_cancellation_stands()
    {
        var (store, _, estimate) = await StoredEstimateAsync();
        store.AgeAll(Stale);

        using (var budget = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
        {
            var result = await ProviderTestHost.Pvgis(Failing("timeout"), new FakeCacheStore(), store).EstimateAsync(Request, budget.Token);
            Assert.True(result.Succeeded, result.Failure?.Message);
            AssertSame(estimate, result.Estimate!);
        }

        using (var budget = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ProviderTestHost.Pvgis(Failing("timeout"), new FakeCacheStore(), new FakePvgisDatasetStore()).EstimateAsync(Request, budget.Token));
    }

    [Theory]
    [InlineData("unavailable", ProviderFailureCodes.Unavailable)]
    [InlineData("timeout", ProviderFailureCodes.Timeout)]
    [InlineData("invalid", ProviderFailureCodes.ResponseInvalid)]
    public async Task Without_a_stored_response_the_failure_is_explicit_and_nothing_is_cached_or_stored(string mode, string code)
    {
        var store = new FakePvgisDatasetStore();
        var cache = new FakeCacheStore();

        var result = await ProviderTestHost.Pvgis(Failing(mode), cache, store).EstimateAsync(Request, None);

        Assert.Equal((false, code), (result.Succeeded, result.Failure!.Code));
        Assert.Null(result.Estimate);
        Assert.Empty(store.Rows);
        Assert.Empty(cache.Sets);
    }

    public static TheoryData<string> OtherConfigurations => new() { "latitude", "longitude", "peak", "loss", "tilt", "azimuth", "mounting" };

    [Theory]
    [MemberData(nameof(OtherConfigurations))]
    public async Task A_stored_response_never_answers_for_another_configuration(string changed)
    {
        var (store, _, _) = await StoredEstimateAsync();
        var other = changed switch
        {
            "latitude" => Request with { Latitude = 10.7770m },
            "longitude" => Request with { Longitude = 106.7009m },
            "peak" => Request with { PeakPowerKwp = 26.5m },
            "loss" => Request with { SystemLossPercent = 14.1m },
            "tilt" => Request with { TiltDegree = 12.01m },
            "azimuth" => Request with { CompassAzimuthDegree = 90.01m },
            _ => Request with { MountingPlace = PvgisMountingPlaces.Free },
        };

        var result = await ProviderTestHost.Pvgis(Failing("unavailable"), new FakeCacheStore(), store).EstimateAsync(other, None);

        Assert.Equal((false, ProviderFailureCodes.Unavailable), (result.Succeeded, result.Failure!.Code));
        Assert.Single(store.Rows);
    }

    [Fact]
    public async Task A_stale_response_is_refreshed_when_PVGIS_answers()
    {
        var (store, _, _) = await StoredEstimateAsync();
        store.AgeAll(Stale);
        var aged = Assert.Single(store.Rows.Values);
        var stub = new StubHttpMessageHandler().Enqueue(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse());

        var result = await ProviderTestHost.Pvgis(stub, new FakeCacheStore(), store).EstimateAsync(Request, None);

        Assert.True(result.Succeeded);
        Assert.Single(stub.Requests);
        Assert.True(Assert.Single(store.Rows.Values).StoredAt > aged.StoredAt);
    }

    [Fact]
    public async Task An_altered_stored_response_is_ignored_and_a_failure_does_not_replace_it()
    {
        var (store, row, _) = await StoredEstimateAsync();
        var altered = row with { PayloadJson = row.PayloadJson.Replace("3678", "3679") };
        store.Rows[row.CacheKey] = altered;

        var result = await ProviderTestHost.Pvgis(Failing("unavailable"), new FakeCacheStore(), store).EstimateAsync(Request, None);

        Assert.Equal((false, ProviderFailureCodes.Unavailable), (result.Succeeded, result.Failure!.Code));
        Assert.Same(altered, store.Rows[row.CacheKey]);
    }

    [Fact]
    public async Task A_store_outage_leaves_the_provider_path_unchanged()
    {
        var store = new FakePvgisDatasetStore { Fail = true };
        var cache = new FakeCacheStore();
        var ok = await ProviderTestHost.Pvgis(new StubHttpMessageHandler().Enqueue(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse()), cache, store)
            .EstimateAsync(Request, None);
        Assert.True(ok.Succeeded);
        Assert.Single(cache.Sets);

        var failed = await ProviderTestHost.Pvgis(Failing("unavailable"), new FakeCacheStore(), store).EstimateAsync(Request, None);
        Assert.Equal(ProviderFailureCodes.Unavailable, failed.Failure!.Code);
    }

    // ================================================================== seriescalc (hourly data of the shading analysis)

    [Fact]
    public async Task A_successful_hourly_series_is_cached_and_stored_with_exactly_the_returned_values()
    {
        var store = new FakePvgisDatasetStore();
        var cache = new FakeCacheStore();
        var stub = new StubHttpMessageHandler().Enqueue(HttpStatusCode.OK, HourlyBody());

        var result = await ProviderTestHost.Pvgis(stub, cache, store).GetHourlySeriesAsync(HourlyRequest, None);

        Assert.True(result.Succeeded);
        var row = Assert.Single(store.Rows.Values);
        Assert.Equal((PvgisDatasetKinds.Hourly, "solar:pvgis-hourly:5.3:10.7769:106.7008:26.4:14:12:-90:building:crystSi:h1:2021-2023"), (row.Kind, row.CacheKey));
        Assert.Equal(Assert.Single(cache.Sets), row.CacheKey);
        var stored = PersistentDatasetCache.Read<PvHourlySeries>(row, row.CacheKey, row.Kind, s => PvgisDatasetValidation.IsValidHourly(s, 2021, 2023))!;
        AssertSame(result.Series!, stored);
        Assert.Equal((1200.5, 500.125, -3.25), (stored.Records[0].PowerW, stored.Records[0].BeamW, stored.Records[1].SunHeightDegree));

        // A second request is answered by the shared cache.
        var again = await ProviderTestHost.Pvgis(stub, cache, store).GetHourlySeriesAsync(HourlyRequest, None);
        AssertSame(result.Series!, again.Series!);
        Assert.Single(stub.Requests);
    }

    [Theory]
    [MemberData(nameof(FailureModes))]
    public async Task When_PVGIS_fails_the_last_valid_hourly_series_answers_and_is_never_replaced(string mode)
    {
        var (store, _, series) = await StoredHourlyAsync();
        store.AgeAll(Stale);
        var aged = Assert.Single(store.Rows.Values);
        var stub = Failing(mode);

        var result = await ProviderTestHost.Pvgis(stub, new FakeCacheStore(), store).GetHourlySeriesAsync(HourlyRequest, None);

        Assert.True(result.Succeeded, result.Failure?.Message);
        Assert.NotEmpty(stub.Requests);
        AssertSame(series, result.Series!);
        Assert.Same(aged, Assert.Single(store.Rows.Values));
    }

    [Fact]
    public async Task A_fresh_hourly_series_answers_a_Redis_outage_without_PVGIS_and_never_answers_another_configuration()
    {
        var (store, _, series) = await StoredHourlyAsync();
        var stub = Failing("unavailable");

        var hit = await ProviderTestHost.Pvgis(stub, new FakeCacheStore { Fail = true }, store).GetHourlySeriesAsync(HourlyRequest, None);
        Assert.True(hit.Succeeded);
        Assert.Empty(stub.Requests);
        AssertSame(series, hit.Series!);

        foreach (var other in new[] { HourlyRequest with { StartYear = 2022 }, HourlyRequest with { PeakPowerKwp = 26.5m }, HourlyRequest with { TiltDegree = 13m } })
        {
            var miss = await ProviderTestHost.Pvgis(Failing("unavailable"), new FakeCacheStore(), store).GetHourlySeriesAsync(other, None);
            Assert.Equal((false, ProviderFailureCodes.Unavailable), (miss.Succeeded, miss.Failure!.Code));
        }
        Assert.Single(store.Rows);
    }

    [Fact]
    public async Task A_stored_hourly_series_outside_the_requested_years_is_invalid_and_ignored()
    {
        var (store, row, series) = await StoredHourlyAsync();
        var outOfRange = series with { Records = series.Records.Select(r => r with { HourStartUtc = r.HourStartUtc.AddYears(5) }).ToList() };
        store.Rows[row.CacheKey] = PersistentDatasetCache.Create(row.CacheKey, PvgisDatasetKinds.Hourly, outOfRange, row.StoredAt);

        var result = await ProviderTestHost.Pvgis(Failing("unavailable"), new FakeCacheStore(), store).GetHourlySeriesAsync(HourlyRequest, None);

        Assert.Equal((false, ProviderFailureCodes.Unavailable), (result.Succeeded, result.Failure!.Code));
    }
}
