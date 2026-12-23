using System.Globalization;
using System.Net;
using System.Text;
using SmartSolar.Modules.SolarSimulation.Constants;
using SmartSolar.Modules.SolarSimulation.CreateSimulation;
using SmartSolar.Modules.SolarSimulation.Energy;
using SmartSolar.Modules.SolarSimulation.Installation;
using SmartSolar.Modules.SolarSimulation.Models;
using SmartSolar.Modules.PreSurvey.Surface;
using SmartSolar.Modules.SolarSimulation.Regional;
using SmartSolar.Modules.SolarSimulation.Shading;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.ExternalProviders;

namespace SmartSolar.Tests.Unit.SolarSimulation;

/// <summary>
/// End to end through the simulation handler and the real PVGIS client (stub HTTP, SYNTHETIC values): the first simulation stores every PVGIS
/// response (26 regional samples × 2 mounting places, the hourly shading series) and the complete regional aggregates; a later simulation in a
/// new process (empty Redis) while PVGIS is down produces exactly the same energy and shading numbers from the stored data; without stored data
/// the energy and shading components report explicit failures instead of values.
/// </summary>
[Collection(WallClockSensitiveCollection.Name)]
public sealed class SimulationPvgisFallbackTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>PVcalc: the synthetic monthly body; seriescalc: the synthetic hourly series of the requested site, system and years as PVGIS JSON.</summary>
    private static StubHttpMessageHandler PvgisUp() => new StubHttpMessageHandler().Respond((request, _) =>
    {
        var url = request.RequestUri!.ToString();
        return Task.FromResult(StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK,
            url.Contains("seriescalc?", StringComparison.Ordinal) ? SeriescalcBody(url) : PvgisV53ClientTests.SyntheticResponse()));
    });

    private static StubHttpMessageHandler PvgisDown() => new StubHttpMessageHandler().Always(HttpStatusCode.ServiceUnavailable, "{}");

    private static string SeriescalcBody(string url)
    {
        var q = new Uri(url).Query.TrimStart('?').Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1]);
        decimal D(string k) => decimal.Parse(q[k], CultureInfo.InvariantCulture);
        var series = FakePvEnergyEstimator.SyntheticHourly(new PvHourlyRequest(D("lat"), D("lon"), D("peakpower"), D("loss"), D("angle"), 0m,
            q["mountingplace"], int.Parse(q["startyear"], CultureInfo.InvariantCulture), int.Parse(q["endyear"], CultureInfo.InvariantCulture))).Series!;
        static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        var rows = new StringBuilder();
        foreach (var r in series.Records)
        {
            if (rows.Length > 0) rows.Append(',');
            rows.Append("{\"time\":\"").Append(r.HourStartUtc.ToString("yyyyMMdd:HH", CultureInfo.InvariantCulture)).Append("10\",\"P\":").Append(N(r.PowerW))
                .Append(",\"Gb(i)\":").Append(N(r.BeamW)).Append(",\"Gd(i)\":").Append(N(r.DiffuseW)).Append(",\"Gr(i)\":").Append(N(r.ReflectedW))
                .Append(",\"H_sun\":").Append(N(r.SunHeightDegree)).Append('}');
        }
        return "{\"inputs\":{\"meteo_data\":{\"radiation_db\":\"PVGIS-SARAH3\",\"meteo_db\":\"ERA5\",\"year_min\":" + q["startyear"] + ",\"year_max\":" + q["endyear"]
               + "}},\"outputs\":{\"hourly\":[" + rows + "]},\"meta\":{}}";
    }

    private static async Task<SimulationDetail> SimulateAsync(StubHttpMessageHandler pvgis, FakePvgisDatasetStore store, decimal ratedPowerW = 550m,
        decimal length = 12m, decimal? systemLoss = null)
    {
        await using var ctx = new PreSurveyTestContext { PvgisDatasets = store };
        // A new process: its own (empty) shared caches; only the durable store is shared.
        var client = ProviderTestHost.Pvgis(pvgis, new FakeCacheStore(), store);
        ctx.PvEnergy.Handler = client.EstimateAsync;
        ctx.PvEnergy.HourlyHandler = client.GetHourlySeriesAsync;
        var (user, draft) = await ctx.SeedDraftWithSurfaceAsync([new SurfaceObstacle("Water Tank", 6m, 4m, 1.5m, 2m, 1.8m)], length: length);
        var product = await ctx.SeedPanelProductAsync(ratedPowerW: ratedPowerW);
        var result = await ctx.CreateSimulationHandler().HandleAsync(new CreateSimulationCommand(user.Id, draft.Id, 1, product.Id, MountingTypes.Flush,
            null, null, new InstallationRequest(null, null, null, null, null), systemLoss), None);
        Assert.Equal(CreateSimulationOutcome.Created, result.Outcome);
        return result.Simulation!;
    }

    [Fact]
    public async Task A_simulation_during_a_PVGIS_outage_reproduces_the_stored_results_exactly_and_without_stored_data_reports_explicit_failures()
    {
        var store = new FakePvgisDatasetStore();
        var online = await SimulateAsync(PvgisUp(), store);
        Assert.Equal((ComponentStatusCodes.Succeeded, ComponentStatusCodes.Succeeded), (online.Energy.Status, online.Shading!.Status));
        Assert.Equal(2 * RegionalTestSupport.SampleCount, store.OfKind(PvgisDatasetKinds.Pvcalc).Count());
        Assert.Equal(2, store.OfKind(PvgisDatasetKinds.RegionalPv).Count());
        Assert.Single(store.OfKind(PvgisDatasetKinds.Hourly));

        // Later, after Redis lost everything and the stored data aged past its freshness: PVGIS is asked, is down, and the stored data answers.
        store.AgeAll(TimeSpan.FromHours(200));
        var down = PvgisDown();
        var offline = await SimulateAsync(down, store);

        Assert.NotEmpty(down.Requests);
        Assert.Equal((ComponentStatusCodes.Succeeded, ComponentStatusCodes.Succeeded), (offline.Energy.Status, offline.Shading!.Status));
        Assert.Equal(online.Energy.AnnualEnergyKwh, offline.Energy.AnnualEnergyKwh);
        Assert.Equal(online.Energy.AnnualEnergyBeforeShadingKwh, offline.Energy.AnnualEnergyBeforeShadingKwh);
        Assert.Equal(online.Energy.SpecificYieldKwhPerKwpYear, offline.Energy.SpecificYieldKwhPerKwpYear);
        Assert.Equal(online.Energy.Monthly, offline.Energy.Monthly);
        Assert.Equal(online.Energy.Scenarios.Select(s => (s.Role, s.AnnualEnergyKwh)), offline.Energy.Scenarios.Select(s => (s.Role, s.AnnualEnergyKwh)));
        Assert.Equal((online.Shading.AnnualLossPercent, online.Shading.AnnualEnergyLossKwh), (offline.Shading.AnnualLossPercent, offline.Shading.AnnualEnergyLossKwh));
        Assert.Equal(RegionalQualities.Complete, offline.Energy.Regional!.Quality);

        // No stored data and PVGIS down: explicit failures, no numbers.
        var none = await SimulateAsync(PvgisDown(), new FakePvgisDatasetStore());
        Assert.Equal(ComponentStatusCodes.Failed, none.Energy.Status);
        Assert.NotNull(none.Energy.Reason);
        Assert.Null(none.Energy.AnnualEnergyKwh);
        Assert.Equal((ComponentStatusCodes.Unavailable, ShadingReasons.EnergyUnavailable), (none.Shading!.Status, none.Shading.Reason));

        // Energy stored but no hourly series: the energy answers from the store, the shading reports the hourly failure explicitly.
        var energyOnly = new FakePvgisDatasetStore();
        foreach (var row in store.Rows.Values.Where(r => r.Kind != PvgisDatasetKinds.Hourly)) energyOnly.Rows[row.CacheKey] = row;
        var partial = await SimulateAsync(PvgisDown(), energyOnly);
        Assert.Equal(ComponentStatusCodes.Succeeded, partial.Energy.Status);
        Assert.Equal(online.Energy.AnnualEnergyBeforeShadingKwh, partial.Energy.AnnualEnergyBeforeShadingKwh);
        Assert.Equal((ComponentStatusCodes.Failed, ShadingReasons.HourlyDataFailed, ProviderFailureCodes.Unavailable),
            (partial.Shading!.Status, partial.Shading.Reason, partial.Shading.Failure?.Code));
    }

    /// <summary>PVcalc down; seriescalc (the site's hourly series for the shading analysis) answers.</summary>
    private static StubHttpMessageHandler PvgisHourlyOnly() => new StubHttpMessageHandler().Respond((request, _) =>
    {
        var url = request.RequestUri!.ToString();
        return Task.FromResult(url.Contains("seriescalc?", StringComparison.Ordinal)
            ? StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, SeriescalcBody(url))
            : StubHttpMessageHandler.JsonResponse(HttpStatusCode.ServiceUnavailable, "{}"));
    });

    private static async Task<FakePvgisDatasetStore> ReferenceOnlyStoreAsync()
    {
        var store = new FakePvgisDatasetStore();
        foreach (var row in await RegionalReferenceSeedTests.RowsAsync()) store.Rows[row.CacheKey] = row;
        return store;
    }

    [Fact]
    public async Task Without_PVGIS_or_exact_data_the_seeded_reference_yield_per_kWp_is_scaled_to_each_systems_capacity_and_labelled()
    {
        var free = await RegionalReferenceSeedTests.FreeReferenceAsync();
        var building = RegionalReferenceSeedTests.BuildingReference();
        static decimal Expected(RegionalPvBaseline b, decimal kwp) => b.Monthly.Sum(m => Math.Round(m.SpecificYieldKwhPerKwp * kwp, 2, MidpointRounding.AwayFromZero));

        var results = new List<SimulationDetail>();
        foreach (var (rated, length) in new[] { (550m, 12m), (400m, 12m), (550m, 6m) })
        {
            var down = PvgisDown();
            var r = await SimulateAsync(down, await ReferenceOnlyStoreAsync(), rated, length);
            var kwp = r.Layout.InstalledCapacityKwp;
            Assert.Equal(Math.Round(r.Layout.PanelCount * rated / 1000m, 3), kwp);
            Assert.Equal(ComponentStatusCodes.Succeeded, r.Energy.Status);
            Assert.Contains(r.Warnings, w => w.Code == SimulationWarningCodes.RegionalReferenceYield);
            // Flush mount: primary = building reference, comparison = free reference; each = Σ round(Y_ref[m] × kWp); no loss applied again.
            var (primary, comparison) = (r.Energy.Scenarios[0], r.Energy.Scenarios[1]);
            Assert.Equal((PvgisMountingPlaces.Building, 25m, -90m), (primary.MountingPlace, primary.Provider!.AngleSentDegree, primary.Provider.AspectSentDegree));
            Assert.Equal(Expected(building, kwp), primary.AnnualEnergyKwh);
            Assert.Equal(Expected(free, kwp), comparison.AnnualEnergyKwh);
            Assert.Equal(primary.AnnualEnergyKwh, r.Energy.AnnualEnergyBeforeShadingKwh);
            Assert.Equal(r.Energy.AnnualEnergyKwh, r.Energy.Monthly.Sum(m => m.EnergyKwh));
            Assert.Equal(12, r.Energy.Monthly.Count);
            Assert.Contains(r.Warnings, w => w.Code == SimulationWarningCodes.ShadingNotApplied);   // no hourly data: the existing warning stays
            results.Add(r);
        }

        // Proportional to the installed capacity: other panel power (same layout) and other panel count (smaller surface).
        Assert.Equal(results[0].Layout.PanelCount, results[1].Layout.PanelCount);
        Assert.True(results[2].Layout.PanelCount < results[0].Layout.PanelCount);
        foreach (var r in results.Skip(1))
        {
            var ratio = r.Layout.InstalledCapacityKwp / results[0].Layout.InstalledCapacityKwp;
            Assert.InRange(r.Energy.AnnualEnergyBeforeShadingKwh!.Value / results[0].Energy.AnnualEnergyBeforeShadingKwh!.Value, ratio - 0.0005m, ratio + 0.0005m);
        }

        // Without a seeded reference the failure stays explicit.
        var none = await SimulateAsync(PvgisDown(), new FakePvgisDatasetStore());
        Assert.Equal(ComponentStatusCodes.Failed, none.Energy.Status);
        Assert.DoesNotContain(none.Warnings, w => w.Code == SimulationWarningCodes.RegionalReferenceYield);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(8.5)]
    [InlineData(14)]
    public async Task Another_system_loss_replaces_the_references_14_percent_by_the_relative_loss_factor_without_applying_it_twice(double loss)
    {
        var l = (decimal)loss;
        var factor = (1m - l / 100m) / (1m - 14m / 100m);
        var building = RegionalReferenceSeedTests.BuildingReference();
        var free = await RegionalReferenceSeedTests.FreeReferenceAsync();
        static decimal Expected(RegionalPvBaseline b, decimal f, decimal kwp)
            => b.Monthly.Sum(m => Math.Round(m.SpecificYieldKwhPerKwp * f * kwp, 2, MidpointRounding.AwayFromZero));

        var r = await SimulateAsync(PvgisDown(), await ReferenceOnlyStoreAsync(), systemLoss: l);
        var kwp = r.Layout.InstalledCapacityKwp;
        Assert.Equal(ComponentStatusCodes.Succeeded, r.Energy.Status);
        Assert.Equal(Expected(building, factor, kwp), r.Energy.Scenarios[0].AnnualEnergyKwh);
        Assert.Equal(Expected(free, factor, kwp), r.Energy.Scenarios[1].AnnualEnergyKwh);
        Assert.Equal(14m, r.Energy.Scenarios[0].Provider!.SystemLossPercent);          // the PVGIS parameters actually used
        var warning = Assert.Single(r.Warnings, w => w.Code == SimulationWarningCodes.RegionalReferenceYield && w.Message.Contains("building"));
        Assert.Equal(l != 14m, warning.Message.Contains("relative factor"));
        Assert.Contains(r.Warnings, w => w.Code == SimulationWarningCodes.ShadingNotApplied);
    }

    [Fact]
    public async Task On_the_reference_yield_the_site_shading_loss_is_applied_once_when_the_hourly_series_is_available()
    {
        var r = await SimulateAsync(PvgisHourlyOnly(), await ReferenceOnlyStoreAsync());
        Assert.Equal((ComponentStatusCodes.Succeeded, ComponentStatusCodes.Succeeded), (r.Energy.Status, r.Shading!.Status));
        Assert.Contains(r.Warnings, w => w.Code == SimulationWarningCodes.RegionalReferenceYield);
        var before = r.Energy.AnnualEnergyBeforeShadingKwh!.Value;
        Assert.Equal(r.Energy.Scenarios[0].AnnualEnergyKwh, before);
        Assert.True(r.Energy.AnnualEnergyKwh < before);
        Assert.Equal(r.Shading.AnnualEnergyAfterShadingKwh, r.Energy.AnnualEnergyKwh);
        Assert.Equal(before - r.Shading.AnnualEnergyLossKwh, r.Energy.AnnualEnergyKwh);   // once, on the unshaded reference energy
        Assert.Equal(r.Energy.AnnualEnergyKwh, r.Energy.Monthly.Sum(m => m.EnergyKwh));
    }
}
