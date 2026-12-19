using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using SmartSolar.Infrastructure.ExternalProviders;
using SmartSolar.Modules.Common.Caching;
using SmartSolar.Modules.SolarSimulation.Constants;
using SmartSolar.Modules.SolarSimulation.CreateSimulation;
using SmartSolar.Modules.SolarSimulation.Energy;
using SmartSolar.Modules.SolarSimulation.Regional;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.ExternalProviders;

namespace SmartSolar.Tests.Unit.SolarSimulation;

/// <summary>
/// Reliability of the regional PVGIS baseline (production failure 2026-12-19: PVGIS reset connections, 25/26 samples, covered weight 0.939225473
/// below the 0.95 minimum). Root cause measured against the real API: the PVGIS front end resets a large share of requests that carry no
/// User-Agent, and .NET HttpClient sends none. Covered here: connection resets through the real client and resilience pipeline, partial coverage,
/// per-sample cache reuse across attempts, recovery of the few missing samples inside one computation (never a substitute value), and NASA POWER
/// climate staying available when PVGIS fails. Provider data: the REAL recorded responses of the shipped dataset, or SYNTHETIC JSON.
/// </summary>
public sealed class RegionalBaselineReliabilityTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static RegionalDataset Dataset => RegionalTestSupport.Dataset;

    /// <summary>HCM79-024: the heaviest sample (0.060774527), the one missing in production.</summary>
    private static RegionalSample Heavy => Dataset.Samples.Single(s => s.LocationId == "HCM79-024");

    private static RegionalSample ConDao => Dataset.Samples.Single(s => s.Latitude < 9m);

    private static readonly RegionalPvRequest Reference = new(14m, 10m, 180m, PvgisMountingPlaces.Free);

    /// <summary>PVGIS fake: answers with the recorded real response unless <c>fail</c> says otherwise for this (sample, n-th call of that sample).</summary>
    private sealed class ScriptedPv(Func<RegionalSample, int, CancellationToken, Task<PvEnergyResult?>>? fail = null) : IPvEnergyEstimator
    {
        private readonly ConcurrentDictionary<string, int> _calls = new();
        public readonly ConcurrentQueue<string> Order = new();
        public int Calls => _calls.Values.Sum();
        public int CallsOf(RegionalSample s) => _calls.GetValueOrDefault(s.LocationId);
        public PvEnergySettings Settings { get; } = new("PVGIS", "5.3", "crystSi", true);

        public async Task<PvEnergyResult> EstimateAsync(PvEnergyRequest request, CancellationToken cancellationToken)
        {
            var sample = Dataset.Samples.Single(s => s.Latitude == request.Latitude && s.Longitude == request.Longitude);
            var n = _calls.AddOrUpdate(sample.LocationId, 1, (_, c) => c + 1);
            Order.Enqueue(sample.LocationId);
            if (fail is not null && await fail(sample, n, cancellationToken) is { } failure) return failure;
            return await RegionalTestSupport.RealPvHandler()(request, cancellationToken);
        }

        public Task<PvHourlyResult> GetHourlySeriesAsync(PvHourlyRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static Task<PvEnergyResult?> Fail(string code) => Task.FromResult<PvEnergyResult?>(PvEnergyResult.Fail(code, code));

    private static Task<PvEnergyResult?> Ok => Task.FromResult<PvEnergyResult?>(null);

    private static RegionalBaselineRuntime Runtime(int rounds = 2, int maxSamples = 5, int budgetSeconds = 25, int marginMs = 2000)
        => RegionalTestSupport.Runtime(new RegionalBaselineOptions
        {
            WarmClimateOnStartup = false, SampleRecoveryDelayMilliseconds = 1, SampleRecoveryRounds = rounds, SampleRecoveryMaxSamples = maxSamples,
            ComputationBudgetSeconds = budgetSeconds, SampleRecoveryDeadlineMarginMilliseconds = marginMs,
        });

    // ================================================================== PVGIS client: resets, User-Agent, cookies, cache

    private static readonly PvEnergyRequest ClientRequest = new(10.8404m, 106.6586m, 1m, 14m, 10m, 180m, PvgisMountingPlaces.Building);

    [Fact]
    public async Task A_connection_reset_is_retried_and_the_success_is_cached_for_later_attempts()
    {
        var stub = new StubHttpMessageHandler()
            .EnqueueThrow(StubHttpMessageHandler.ConnectionReset())
            .EnqueueThrow(StubHttpMessageHandler.ConnectionReset())
            .Enqueue(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse());
        var cache = new FakeCacheStore();
        var client = ProviderTestHost.Pvgis(stub, cache);

        var result = await client.EstimateAsync(ClientRequest, None);

        Assert.True(result.Succeeded, result.Failure?.Message);
        Assert.Equal(3, stub.Requests.Count);       // two resets, then the answer
        Assert.Single(cache.Sets);
        Assert.True((await client.EstimateAsync(ClientRequest, None)).Succeeded);
        Assert.Equal(3, stub.Requests.Count);       // served from the per-sample cache
    }

    [Fact]
    public async Task Connection_resets_on_every_attempt_are_reported_as_unavailable_never_as_zero_energy_and_never_cached()
    {
        var stub = new StubHttpMessageHandler().Respond((_, _) => Task.FromException<HttpResponseMessage>(StubHttpMessageHandler.ConnectionReset()));
        var cache = new FakeCacheStore();

        var result = await ProviderTestHost.Pvgis(stub, cache).EstimateAsync(ClientRequest, None);

        Assert.Equal((false, ProviderFailureCodes.Unavailable), (result.Succeeded, result.Failure!.Code));
        Assert.Null(result.Estimate);
        Assert.Equal(5, stub.Requests.Count);       // 1 + MaxRetryAttempts (4)
        Assert.Empty(cache.Sets);
    }

    [Fact]
    public async Task Every_PVGIS_request_carries_a_user_agent_and_the_production_handler_keeps_no_cookie_jar()
    {
        var stub = new StubHttpMessageHandler().Always(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse());
        await ProviderTestHost.Pvgis(stub, new FakeCacheStore()).EstimateAsync(ClientRequest, None);
        Assert.Equal("pvgis-api-client/1.0", Assert.Single(stub.Requests).Headers.UserAgent.ToString());

        // The production registration (no test override): the primary handler is a SocketsHttpHandler without cookies, so the F5 persistence
        // cookie never pins requests (and retries) to one backend member.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ICacheStore>(new FakeCacheStore());
        ExternalProvidersRegistration.AddPvgisClient(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        HttpMessageHandler? handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(nameof(IPvEnergyEstimator));
        while (handler is DelegatingHandler d) handler = d.InnerHandler;
        var primary = Assert.IsType<SocketsHttpHandler>(handler);
        Assert.False(primary.UseCookies);

        // A configured User-Agent must be valid.
        var invalid = new ServiceCollection();
        invalid.AddLogging();
        invalid.AddSingleton<ICacheStore>(new FakeCacheStore());
        ExternalProvidersRegistration.AddPvgisClient(invalid, new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Providers:Pvgis:UserAgent"] = " " }).Build());
        using var invalidProvider = invalid.BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() => invalidProvider.GetRequiredService<IOptions<PvgisOptions>>().Value);
    }

    /// <summary>A cache whose write happens while the caller's budget expires (the write observes the token it is given).</summary>
    private sealed class BudgetExpiresDuringWrite(CancellationTokenSource budget) : ICacheStore
    {
        public readonly FakeCacheStore Inner = new();
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) => Inner.GetAsync<T>(key, cancellationToken);
        public Task SetAsync<T>(string key, T value, TimeSpan expiration, CancellationToken cancellationToken = default)
        {
            budget.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return Inner.SetAsync(key, value, expiration, cancellationToken);
        }
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => Inner.RemoveAsync(key, cancellationToken);
    }

    [Fact]
    public async Task A_budget_expiring_during_the_cache_write_never_discards_a_successful_PVGIS_result()
    {
        using var budget = new CancellationTokenSource();
        var cache = new BudgetExpiresDuringWrite(budget);
        var stub = new StubHttpMessageHandler().Enqueue(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse());

        var result = await ProviderTestHost.Pvgis(stub, cache).EstimateAsync(ClientRequest, budget.Token);

        Assert.True(result.Succeeded);
        Assert.True(budget.IsCancellationRequested);
        Assert.Single(cache.Inner.Sets);   // kept for the next attempt
    }

    // ================================================================== regional recovery of missing samples

    [Fact]
    public async Task A_transiently_missing_heavy_sample_is_recovered_in_the_same_computation_and_the_complete_result_is_cached()
    {
        var pv = new ScriptedPv((s, n, _) => s == Heavy && n == 1 ? Fail(ProviderFailureCodes.Unavailable) : Ok);
        var cache = new FakeCacheStore();

        var result = await RegionalTestSupport.Provider(pv, new FakeClimateContextProvider(), cache, Runtime()).GetPvBaselineAsync(Reference, None);

        Assert.True(result.Succeeded);
        Assert.Equal((RegionalQualities.Complete, 26, 1m), (result.Baseline!.Coverage.Quality, result.Coverage!.SucceededSampleCount, result.Coverage.CoveredWeightFraction));
        Assert.Equal((27, 2), (pv.Calls, pv.CallsOf(Heavy)));          // only the missing sample is requested again
        Assert.Equal(1446.13m, Math.Round(result.Baseline.AnnualSpecificYieldKwhPerKwp, 2));   // the full real-data baseline, nothing substituted
        Assert.Single(cache.Sets);
    }

    [Fact]
    public async Task A_persistently_missing_heavy_sample_fails_below_95_percent_as_in_production_without_substitution_or_caching()
    {
        var pv = new ScriptedPv((s, _, _) => s == Heavy ? Fail(ProviderFailureCodes.Unavailable) : Ok);
        var cache = new FakeCacheStore();

        var result = await RegionalTestSupport.Provider(pv, new FakeClimateContextProvider(), cache, Runtime()).GetPvBaselineAsync(Reference, None);

        Assert.False(result.Succeeded);
        Assert.Null(result.Baseline);
        Assert.Equal(RegionalFailureCodes.CoverageInsufficient, result.Failure!.Code);
        Assert.Equal((25, 0.939225473m, RegionalQualities.Degraded), (result.Coverage!.SucceededSampleCount, result.Coverage.CoveredWeightFraction, result.Coverage.Quality));
        Assert.Equal(["HCM79-024"], result.Coverage.MissingLocationIds);
        Assert.Equal((28, 3), (pv.Calls, pv.CallsOf(Heavy)));          // 1 + 2 recovery rounds, for that sample only
        Assert.Empty(cache.Sets);

        // Recovery off (rounds 0): exactly the previous behaviour, one request per sample.
        var off = new ScriptedPv((s, _, _) => s == Heavy ? Fail(ProviderFailureCodes.Unavailable) : Ok);
        Assert.False((await RegionalTestSupport.Provider(off, new FakeClimateContextProvider(), new FakeCacheStore(), Runtime(rounds: 0)).GetPvBaselineAsync(Reference, None)).Succeeded);
        Assert.Equal(26, off.Calls);
    }

    [Fact]
    public async Task A_light_missing_sample_is_recovered_too_so_a_degraded_result_becomes_complete_and_otherwise_stays_degraded()
    {
        var once = new ScriptedPv((s, n, _) => s == ConDao && n == 1 ? Fail(ProviderFailureCodes.Timeout) : Ok);   // an attempt timeout, budget intact
        var cache = new FakeCacheStore();
        var recovered = await RegionalTestSupport.Provider(once, new FakeClimateContextProvider(), cache, Runtime()).GetPvBaselineAsync(Reference, None);
        Assert.Equal(RegionalQualities.Complete, recovered.Baseline!.Coverage.Quality);
        Assert.Single(cache.Sets);

        var always = new ScriptedPv((s, _, _) => s == ConDao ? Fail(ProviderFailureCodes.RateLimited) : Ok);
        var degradedCache = new FakeCacheStore();
        var degraded = await RegionalTestSupport.Provider(always, new FakeClimateContextProvider(), degradedCache, Runtime()).GetPvBaselineAsync(Reference, None);
        Assert.Equal((RegionalQualities.Degraded, 25), (degraded.Baseline!.Coverage.Quality, degraded.Baseline.Coverage.SucceededSampleCount));
        Assert.Equal(1m - ConDao.Weight, degraded.Baseline.Coverage.CoveredWeightFraction);   // renormalised over the real samples only
        Assert.Empty(degradedCache.Sets);                                                        // DEGRADED is never cached
    }

    [Fact]
    public async Task A_broad_outage_or_a_permanent_rejection_is_not_requested_again()
    {
        var heaviest = Dataset.Samples.OrderByDescending(s => s.Weight).Take(6).ToHashSet();
        var outage = new ScriptedPv((s, _, _) => heaviest.Contains(s) ? Fail(ProviderFailureCodes.Unavailable) : Ok);
        var broad = await RegionalTestSupport.Provider(outage, new FakeClimateContextProvider(), new FakeCacheStore(), Runtime()).GetPvBaselineAsync(Reference, None);
        Assert.Equal((false, RegionalFailureCodes.CoverageInsufficient), (broad.Succeeded, broad.Failure!.Code));
        Assert.Equal(26, outage.Calls);   // 6 transient failures > 5: nothing extra is sent to a struggling provider

        var rejected = new ScriptedPv((s, _, _) => s == Heavy ? Fail(ProviderFailureCodes.RejectedRequest) : Ok);
        Assert.False((await RegionalTestSupport.Provider(rejected, new FakeClimateContextProvider(), new FakeCacheStore(), Runtime()).GetPvBaselineAsync(Reference, None)).Succeeded);
        Assert.Equal((26, 1), (rejected.Calls, rejected.CallsOf(Heavy)));
    }

    [Fact]
    public async Task Missing_samples_are_recovered_heaviest_first()
    {
        var three = Dataset.Samples.Where(s => s.LocationId is "HCM79-001" or "HCM79-024" or "HCM79-010").ToHashSet();
        var pv = new ScriptedPv((s, n, _) => three.Contains(s) && n == 1 ? Fail(ProviderFailureCodes.Unavailable) : Ok);

        var result = await RegionalTestSupport.Provider(pv, new FakeClimateContextProvider(), new FakeCacheStore(), Runtime()).GetPvBaselineAsync(Reference, None);

        Assert.Equal(RegionalQualities.Complete, result.Baseline!.Coverage.Quality);
        Assert.Equal(["HCM79-024", "HCM79-010", "HCM79-001"], pv.Order.Skip(26).ToList());   // weights 0.0608, 0.0205, 0.0119
    }

    [Fact]
    public async Task Recovery_stops_at_its_deadline_and_keeps_the_first_failure_so_callers_still_get_the_result_in_time()
    {
        // Budget 5 s, recovery deadline 0.5 s after the start: the recovery request hangs and is cut off.
        var pv = new ScriptedPv(async (s, n, token) =>
        {
            if (s != Heavy) return null;
            if (n == 1) return PvEnergyResult.Fail(ProviderFailureCodes.Unavailable, "reset");
            await Task.Delay(Timeout.Infinite, token);
            return null;
        });
        var cache = new FakeCacheStore();
        var watch = Stopwatch.StartNew();

        var result = await RegionalTestSupport.Provider(pv, new FakeClimateContextProvider(), cache, Runtime(budgetSeconds: 5, marginMs: 4500))
            .GetPvBaselineAsync(Reference, None);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"took {watch.Elapsed}");
        Assert.Equal(RegionalFailureCodes.CoverageInsufficient, result.Failure!.Code);   // the provider failure, not a timeout of our own deadline
        Assert.Equal(0.939225473m, result.Coverage!.CoveredWeightFraction);
        Assert.Empty(cache.Sets);
    }

    // ================================================================== real client: per-sample cache across attempts, provider recovery

    private static string Lat(RegionalSample s) => "lat=" + Math.Round(s.Latitude, 4).ToString(System.Globalization.CultureInfo.InvariantCulture) + "&";

    /// <summary>The real PvgisV53Client (production resilience pipeline, fast test timings) over a URL-keyed stub; heavy-sample requests use <paramref name="heavy"/>.</summary>
    private static (IPvEnergyEstimator Client, StubHttpMessageHandler Stub) RealClient(FakeCacheStore cache, Func<int, Task<HttpResponseMessage>> heavy)
    {
        var heavyCalls = 0;
        var stub = new StubHttpMessageHandler().Respond((request, _) => request.RequestUri!.Query.Contains(Lat(Heavy))
            ? heavy(Interlocked.Increment(ref heavyCalls))
            : Task.FromResult(StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse())));
        return (ProviderTestHost.Pvgis(stub, cache), stub);
    }

    [Fact]
    public async Task A_later_attempt_requests_only_the_samples_still_missing_through_the_real_client_cache()
    {
        var sampleCache = new FakeCacheStore();
        var providerReachable = false;
        var (client, stub) = RealClient(sampleCache, _ => providerReachable
            ? Task.FromResult(StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse()))
            : Task.FromException<HttpResponseMessage>(StubHttpMessageHandler.ConnectionReset()));
        var regionalCache = new FakeCacheStore();
        var runtime = Runtime(rounds: 0);   // isolate the cache behaviour from in-computation recovery

        var first = await RegionalTestSupport.Provider(client, new FakeClimateContextProvider(), regionalCache, runtime).GetPvBaselineAsync(Reference, None);
        Assert.Equal((RegionalFailureCodes.CoverageInsufficient, 0.939225473m), (first.Failure!.Code, first.Coverage!.CoveredWeightFraction));
        Assert.Equal(25 + 5, stub.RequestsSnapshot().Count);   // the reset sample was retried by the pipeline (5 attempts)
        Assert.Equal(25, sampleCache.Sets.Count);               // every successful sample is kept

        providerReachable = true;
        var before = stub.RequestsSnapshot().Count;
        var second = await RegionalTestSupport.Provider(client, new FakeClimateContextProvider(), regionalCache, runtime).GetPvBaselineAsync(Reference, None);

        Assert.Equal(RegionalQualities.Complete, second.Baseline!.Coverage.Quality);
        var added = stub.RequestsSnapshot().Skip(before).ToList();
        Assert.Contains(Lat(Heavy), Assert.Single(added).RequestUri!.Query);   // only the missing sample
        Assert.Single(regionalCache.Sets);
    }

    [Fact]
    public async Task A_provider_that_recovers_after_connection_resets_completes_the_baseline_in_the_same_computation()
    {
        var sampleCache = new FakeCacheStore();
        // Every pipeline attempt of the first pass (5) is reset; the recovery request gets an answer.
        var (client, stub) = RealClient(sampleCache, n => n <= 5
            ? Task.FromException<HttpResponseMessage>(StubHttpMessageHandler.ConnectionReset())
            : Task.FromResult(StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, PvgisV53ClientTests.SyntheticResponse())));
        var regionalCache = new FakeCacheStore();

        var result = await RegionalTestSupport.Provider(client, new FakeClimateContextProvider(), regionalCache, Runtime()).GetPvBaselineAsync(Reference, None);

        Assert.Equal((RegionalQualities.Complete, 26), (result.Baseline!.Coverage.Quality, result.Baseline.Coverage.SucceededSampleCount));
        var requests = stub.RequestsSnapshot();
        Assert.Equal((6, 31), (requests.Count(r => r.RequestUri!.Query.Contains(Lat(Heavy))), requests.Count));
        Assert.Single(regionalCache.Sets);
    }

    // ================================================================== NASA POWER

    [Fact]
    public async Task Climate_samples_are_recovered_the_same_way()
    {
        var calls = new ConcurrentDictionary<decimal, int>();
        var climate = new FakeClimateContextProvider
        {
            Handler = (lat, lon, token) => calls.AddOrUpdate(lat, 1, (_, c) => c + 1) == 1 && lat == Heavy.Latitude
                ? Task.FromResult(ClimateContextResult.Fail(ProviderFailureCodes.Unavailable, "reset"))
                : RegionalTestSupport.RealClimateHandler()(lat, lon, token),
        };

        var result = await RegionalTestSupport.Provider(new ScriptedPv(), climate, new FakeCacheStore(), Runtime()).GetClimateBaselineAsync(None);

        Assert.Equal(RegionalQualities.Complete, result.Baseline!.Coverage.Quality);
        Assert.Equal(27, climate.Calls);
    }

    private static async Task<(Guid User, Guid PreSurvey)> SiteAsync(PreSurveyTestContext ctx)
    {
        var (user, draft) = await ctx.SeedDraftWithSurfaceAsync(null, tilt: 15m, azimuth: 180m, length: 12m);
        await ctx.Db.PropertySites.Where(p => p.Id == draft.PropertyId).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.ProvinceCode, "79").SetProperty(p => p.Latitude, 10.7725m).SetProperty(p => p.Longitude, 106.6980m));
        ctx.Db.ChangeTracker.Clear();
        return (user.Id, draft.Id);
    }

    [Fact]
    public async Task A_PVGIS_outage_never_hides_the_independently_available_NASA_POWER_climate()
    {
        await using var ctx = new PreSurveyTestContext();
        var product = await ctx.SeedPanelProductAsync();
        ctx.PvEnergy.Handler = (_, _) => Task.FromResult(PvEnergyResult.Fail(ProviderFailureCodes.Unavailable, "Connection reset by peer"));
        var (user, preSurvey) = await SiteAsync(ctx);
        var command = new CreateSimulationCommand(user, preSurvey, 1, product.Id, MountingTypes.Flush, null, null,
            new SmartSolar.Modules.SolarSimulation.Installation.InstallationRequest(null, null, null, null, null), null);

        var r = (await ctx.CreateSimulationHandler().HandleAsync(command, None)).Simulation!;

        Assert.Equal((ComponentStatusCodes.Failed, RegionalFailureCodes.CoverageInsufficient), (r.Energy.Status, r.Energy.Reason));
        Assert.Null(r.Energy.AnnualEnergyKwh);                                  // never zero energy
        Assert.Equal((ComponentStatusCodes.Succeeded, null), (r.Climate.Status, r.Climate.Reason));
        Assert.NotNull(r.Climate.Context);                                      // the climate context is shown in full
        Assert.Equal(12, r.Climate.Context!.Monthly.Count);
        Assert.Equal(RegionalQualities.Complete, r.Climate.Regional!.Quality);
        Assert.Equal(SimulationStatusCodes.PartiallyCompleted, r.Status);
        Assert.Contains(r.Warnings, w => w.Code == SimulationWarningCodes.EnergyProviderFailed);
        Assert.DoesNotContain(r.Warnings, w => w.Code == SimulationWarningCodes.ClimateProviderFailed);
        Assert.Equal(26, ctx.Climate.Calls);
        Assert.Equal(52, ctx.PvEnergy.Requests.Count);                          // 2 scenarios × 26; a broad outage is not retried
        Assert.Equal(CreateSimulationOutcome.Created, (await ctx.CreateSimulationHandler().HandleAsync(command, None)).Outcome);   // not reused
    }
}
