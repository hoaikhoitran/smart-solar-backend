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

    private static async Task<SimulationDetail> SimulateAsync(StubHttpMessageHandler pvgis, FakePvgisDatasetStore store)
    {
        await using var ctx = new PreSurveyTestContext { PvgisDatasets = store };
        // A new process: its own (empty) shared caches; only the durable store is shared.
        var client = ProviderTestHost.Pvgis(pvgis, new FakeCacheStore(), store);
        ctx.PvEnergy.Handler = client.EstimateAsync;
        ctx.PvEnergy.HourlyHandler = client.GetHourlySeriesAsync;
        var (user, draft) = await ctx.SeedDraftWithSurfaceAsync([new SurfaceObstacle("Water Tank", 6m, 4m, 1.5m, 2m, 1.8m)]);
        var product = await ctx.SeedPanelProductAsync();
        var result = await ctx.CreateSimulationHandler().HandleAsync(new CreateSimulationCommand(user.Id, draft.Id, 1, product.Id, MountingTypes.Flush,
            null, null, new InstallationRequest(null, null, null, null, null), null), None);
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
}
