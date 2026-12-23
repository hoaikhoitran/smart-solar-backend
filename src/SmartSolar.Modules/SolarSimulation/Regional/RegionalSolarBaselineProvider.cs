using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SmartSolar.Modules.Common.Caching;
using SmartSolar.Modules.SolarSimulation.Energy;
using SmartSolar.Modules.SolarSimulation.Geometry;

namespace SmartSolar.Modules.SolarSimulation.Regional;

/// <summary>Section "SolarSimulation:RegionalBaseline".</summary>
public sealed class RegionalBaselineOptions
{
    /// <summary>When false, energy and climate are UNAVAILABLE (REGIONAL_BASELINE_DISABLED); there is never a fallback to a single point.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Dataset directory, relative to the application base directory (or absolute).</summary>
    public string DatasetDirectory { get; set; } = "ReferenceData/RegionalBaseline/hcm-79-2025-equal-area-20km-v1";

    /// <summary>
    /// Process-wide cap on concurrent PVGIS sample requests. 6 lets a flush simulation's 2 × 26 samples, with the retries the PVGIS resets require,
    /// finish well within the provider budget (measured: about 14 s at 6 against 21–23 s at 4); about 6 requests/s, far below the documented
    /// PVGIS limit of 30 requests/s per IP. The share of reset requests did not grow with concurrency (2, 4, 6 and 8 measured).
    /// </summary>
    public int MaxConcurrentPvgisRequests { get; set; } = 6;

    /// <summary>Process-wide cap on concurrent NASA POWER sample requests.</summary>
    public int MaxConcurrentNasaRequests { get; set; } = 3;

    /// <summary>
    /// Minimum share (0..1] of the published area weight whose samples must succeed. Below it the baseline FAILS
    /// (REGIONAL_COVERAGE_INSUFFICIENT); at or above it but below 1 it is DEGRADED (renormalised over the succeeded samples, warned, never reused).
    /// </summary>
    public decimal MinCoveredWeightFraction { get; set; } = 0.95m;

    /// <summary>How long a COMPLETE aggregate is kept in the shared cache (hours). DEGRADED or failed aggregates are never cached.</summary>
    public int CacheHours { get; set; } = 168;

    /// <summary>Compute the (configuration-independent) climate aggregate in the background at startup.</summary>
    public bool WarmClimateOnStartup { get; set; } = true;

    /// <summary>
    /// PV reference configurations provisioned in the background at startup: each is read from the shared cache or the durable store, or
    /// computed (complete only) and persisted, so simulations with exactly these parameters keep working through a PVGIS outage.
    /// </summary>
    public List<RegionalPvPreloadConfiguration> PreloadPvConfigurations { get; set; } = [];

    /// <summary>Provision <see cref="PreloadPvConfigurations"/> in the background at startup.</summary>
    public bool PreloadPvOnStartup { get; set; } = true;

    /// <summary>
    /// Fixed regional reference configurations (one per mounting place and system loss) whose persisted 1 kWp aggregates a simulation uses,
    /// labelled as a regional reference estimate, when PVGIS and the data of its exact configuration are unavailable. Seeded from real
    /// PVGIS data (guides/SMARTSOLAR_PVGIS_REGIONAL_REFERENCE_SEED.sql).
    /// </summary>
    public List<RegionalPvPreloadConfiguration> ReferencePvConfigurations { get; set; } =
    [
        new() { SystemLossPercent = 14m, TiltDegree = 10m, CompassAzimuthDegree = 180m, MountingPlace = PvgisMountingPlaces.Free },
        new() { SystemLossPercent = 14m, TiltDegree = 25m, CompassAzimuthDegree = 90m, MountingPlace = PvgisMountingPlaces.Building },
    ];

    /// <summary>
    /// Time budget of one shared aggregate computation (seconds). It runs independently of any single caller, so a caller that stops
    /// waiting (for example the advisor's shorter timeout) does not cancel it; its successful COMPLETE result is cached for the next caller.
    /// </summary>
    public int ComputationBudgetSeconds { get; set; } = 25;

    /// <summary>
    /// Recovery of missing samples inside one computation: when at most this many samples failed with a transient provider error
    /// (unavailable, rate limited or an attempt timeout, never an exhausted budget), only those are requested again, one at a time, heaviest
    /// area weight first. More transient failures means a broad outage: no recovery (nothing extra is sent to a struggling provider).
    /// </summary>
    public int SampleRecoveryMaxSamples { get; set; } = 5;

    /// <summary>Recovery rounds after the first pass (0 turns recovery off).</summary>
    public int SampleRecoveryRounds { get; set; } = 2;

    /// <summary>Pause before the first recovery round (milliseconds); it doubles for every further round.</summary>
    public int SampleRecoveryDelayMilliseconds { get; set; } = 1000;

    /// <summary>
    /// Recovery stops this long (milliseconds) before the computation budget ends, so the aggregate of the samples obtained so far is still
    /// returned within the callers' budgets; a recovery request cut off by this deadline keeps the sample's earlier result.
    /// </summary>
    public int SampleRecoveryDeadlineMarginMilliseconds { get; set; } = 2000;
}

/// <summary>One PV reference configuration to provision (see <see cref="RegionalBaselineOptions.PreloadPvConfigurations"/>).</summary>
public sealed class RegionalPvPreloadConfiguration
{
    public decimal SystemLossPercent { get; set; } = 14m;
    public decimal TiltDegree { get; set; }
    public decimal CompassAzimuthDegree { get; set; }
    public string MountingPlace { get; set; } = PvgisMountingPlaces.Building;

    public RegionalPvRequest ToRequest() => new(SystemLossPercent, TiltDegree, CompassAzimuthDegree, MountingPlace);
}

public enum RegionMembershipStatus
{
    InRegion,
    OutOfRegion,
    Unknown,
}

public static class RegionMembershipBases
{
    /// <summary>The site's official 2025 province code.</summary>
    public const string ProvinceCode = "PROVINCE_CODE";
    /// <summary>No province code: the site coordinates were tested against the verified (simplified) boundary.</summary>
    public const string SiteCoordinates = "SITE_COORDINATES";
    public const string None = "NONE";
}

/// <summary>Whether the regional model applies to a site. The site's own coordinates and commune are never replaced by regional values.</summary>
public sealed record RegionMembership(RegionMembershipStatus Status, string Basis)
{
    public bool InRegion => Status == RegionMembershipStatus.InRegion;
}

public sealed record RegionalPvRequest(decimal SystemLossPercent, decimal TiltDegree, decimal CompassAzimuthDegree, string MountingPlace);

public sealed record RegionalPvResult(RegionalPvBaseline? Baseline, ProviderFailure? Failure, RegionalCoverage? Coverage)
{
    public bool Succeeded => Baseline is not null;

    /// <summary>The baseline is the fixed regional reference configuration's (see <see cref="RegionalBaselineOptions.ReferencePvConfigurations"/>).</summary>
    public bool FromReferenceConfiguration { get; init; }

    /// <summary>
    /// Relative-loss adjustment applied to the reference yield, <c>(1 − L/100) / (1 − L_ref/100)</c>; null when the requested system loss equals the
    /// reference's (PVGIS applies its system loss as one output factor, so the reference loss is replaced, never applied twice).
    /// </summary>
    public decimal? ReferenceLossFactor { get; init; }
}

public sealed record RegionalClimateResult(RegionalClimateBaseline? Baseline, ProviderFailure? Failure, RegionalCoverage? Coverage)
{
    public bool Succeeded => Baseline is not null;
}

/// <summary>The values of the regional model that change results; they go into every simulation fingerprint.</summary>
public sealed record RegionalFingerprint(string AlgorithmVersion, string DatasetKey, string ManifestSha256, string SamplesSha256, int SampleCount,
    decimal ReferenceKwp, decimal MinCoveredWeightFraction, PvEnergySettings PvSettings, ClimateSettings ClimateSettings);

/// <summary>
/// One city-wide solar / climate baseline for the 2025 territory of Ho Chi Minh City (province 79), used by simulations and the solar
/// advisor alike. It never calls a provider at a customer's coordinates.
/// </summary>
public interface IRegionalSolarBaselineProvider
{
    bool Enabled { get; }

    /// <summary>Null when disabled.</summary>
    RegionalDataset? Dataset { get; }

    RegionalFingerprint? Fingerprint { get; }

    RegionMembership ResolveMembership(string? provinceCode, decimal? latitude, decimal? longitude);

    /// <summary>Never throws for provider problems; honours cancellation (the caller's budget).</summary>
    Task<RegionalPvResult> GetPvBaselineAsync(RegionalPvRequest request, CancellationToken cancellationToken);

    /// <summary>Never throws for provider problems; honours cancellation.</summary>
    Task<RegionalClimateResult> GetClimateBaselineAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The persisted 1 kWp aggregate of the fixed reference configuration for this mounting place (shared cache, then the durable store; never
    /// PVGIS), adjusted to this system loss by the relative-loss factor when the reference's loss differs. Fails when none is configured or stored.
    /// </summary>
    Task<RegionalPvResult> GetReferencePvBaselineAsync(string mountingPlace, decimal systemLossPercent, CancellationToken cancellationToken)
        => Task.FromResult(new RegionalPvResult(null, new ProviderFailure(ProviderFailureCodes.Unavailable, "No regional reference yield."), null));
}

/// <summary>
/// Process-wide state of the regional model: the validated dataset, the provider concurrency gates and the in-flight computations
/// (identical concurrent requests share one computation). Singleton.
/// </summary>
public sealed class RegionalBaselineRuntime : IDisposable
{
    public RegionalBaselineRuntime(RegionalBaselineOptions options, RegionalDataset? dataset)
    {
        if (options.Enabled && dataset is null) throw new ArgumentException("An enabled regional baseline needs a dataset.", nameof(dataset));
        Options = options;
        Dataset = options.Enabled ? dataset : null;
        PvgisGate = new SemaphoreSlim(Math.Max(1, options.MaxConcurrentPvgisRequests));
        NasaGate = new SemaphoreSlim(Math.Max(1, options.MaxConcurrentNasaRequests));
    }

    public RegionalBaselineOptions Options { get; }
    public RegionalDataset? Dataset { get; }
    public SemaphoreSlim PvgisGate { get; }
    public SemaphoreSlim NasaGate { get; }
    internal ConcurrentDictionary<string, Lazy<Task<object>>> InFlight { get; } = new();

    /// <summary>Loads the configured dataset (fail fast when enabled and invalid) and builds the runtime.</summary>
    public static RegionalBaselineRuntime Create(RegionalBaselineOptions options, string baseDirectory)
    {
        if (!options.Enabled) return new RegionalBaselineRuntime(options, null);
        var directory = Path.IsPathRooted(options.DatasetDirectory) ? options.DatasetDirectory : Path.Combine(baseDirectory, options.DatasetDirectory);
        return new RegionalBaselineRuntime(options, RegionalDataset.Load(directory));
    }

    public void Dispose()
    {
        PvgisGate.Dispose();
        NasaGate.Dispose();
    }
}

/// <summary>
/// With an <see cref="IServiceScopeFactory"/> (dependency injection) every shared computation resolves its own provider clients in its
/// own scope, so it never uses a client disposed with the request that started it. Without one (unit tests) the given clients are used.
/// A COMPLETE PV aggregate is also persisted in <paramref name="store"/> (when given) through <see cref="PersistentDatasetCache"/>: a still
/// fresh stored aggregate answers a shared-cache miss, and the last valid one answers when PVGIS fails, times out or the caller's budget ends.
/// </summary>
public sealed class RegionalSolarBaselineProvider(
    RegionalBaselineRuntime runtime,
    IPvEnergyEstimator pvgis,
    IClimateContextProvider climate,
    ICacheStore cache,
    TimeProvider time,
    ILogger<RegionalSolarBaselineProvider> logger,
    IServiceScopeFactory? scopes = null,
    IPvgisDatasetStore? store = null) : IRegionalSolarBaselineProvider
{
    private readonly PersistentDatasetCache _datasets = new(cache, store, time, logger);

    /// <summary>The common reference system: PVGIS energy is linear in peak power, so 1 kWp gives the specific yield.</summary>
    public const decimal ReferenceKwp = 1m;

    public bool Enabled => runtime.Dataset is not null;

    public RegionalDataset? Dataset => runtime.Dataset;

    public RegionalFingerprint? Fingerprint => runtime.Dataset is { } d
        ? new RegionalFingerprint(Constants.AlgorithmVersions.RegionalBaseline, d.DatasetKey, d.ManifestSha256, d.SamplesSha256, d.Samples.Count, ReferenceKwp,
            runtime.Options.MinCoveredWeightFraction, pvgis.Settings, climate.Settings)
        : null;

    public RegionMembership ResolveMembership(string? provinceCode, decimal? latitude, decimal? longitude)
    {
        if (runtime.Dataset is not { } d) return new(RegionMembershipStatus.Unknown, RegionMembershipBases.None);
        if (!string.IsNullOrWhiteSpace(provinceCode))
            return new(provinceCode.Trim() == d.RegionCode ? RegionMembershipStatus.InRegion : RegionMembershipStatus.OutOfRegion, RegionMembershipBases.ProvinceCode);
        if (latitude is { } lat && longitude is { } lon)
            return new(d.Contains(lat, lon) ? RegionMembershipStatus.InRegion : RegionMembershipStatus.OutOfRegion, RegionMembershipBases.SiteCoordinates);
        return new(RegionMembershipStatus.Unknown, RegionMembershipBases.None);
    }

    /// <summary>The shared-cache and store key of a PV aggregate: the complete configuration.</summary>
    public string PvKey(RegionalDataset dataset, RegionalPvRequest request)
    {
        var aspect = Math.Round((decimal)AzimuthConvention.ToPvgisAspect((double)request.CompassAzimuthDegree), 2);
        var s = pvgis.Settings;
        return string.Join(':', "solar", "regional-pv", Constants.AlgorithmVersions.RegionalBaseline, dataset.DatasetKey, dataset.ManifestSha256[..16],
            s.ProviderVersion, s.Technology, s.UseHorizon ? "h1" : "h0", Inv(request.SystemLossPercent), Inv(request.TiltDegree), Inv(aspect), request.MountingPlace,
            Inv(runtime.Options.MinCoveredWeightFraction));
    }

    public async Task<RegionalPvResult> GetReferencePvBaselineAsync(string mountingPlace, decimal systemLossPercent, CancellationToken cancellationToken)
    {
        // A reference with exactly this loss is preferred; otherwise the mounting place's reference, adjusted below.
        var reference = runtime.Options.ReferencePvConfigurations.Where(c => c.MountingPlace == mountingPlace)
            .OrderBy(c => c.SystemLossPercent == systemLossPercent ? 0 : 1).FirstOrDefault();
        if (runtime.Dataset is not { } dataset || reference is null || systemLossPercent is < 0 or >= 100 || reference.SystemLossPercent is < 0 or >= 100)
            return new(null, new ProviderFailure(ProviderFailureCodes.Unavailable, $"No regional reference configuration for {mountingPlace}."), null);
        var key = PvKey(dataset, reference.ToRequest());
        bool IsComplete(RegionalPvBaseline b) => RegionalBaselineValidation.IsCompletePv(b, dataset, ReferenceKwp)
                                                 && b.ReferenceRequest.MountingPlace == mountingPlace && b.ReferenceRequest.SystemLossPercent == reference.SystemLossPercent;
        var baseline = await _datasets.GetCachedAsync<RegionalPvBaseline>(key, cancellationToken) is { } cached && IsComplete(cached)
            ? cached
            : (await _datasets.LoadAsync<RegionalPvBaseline>(key, PvgisDatasetKinds.RegionalPv, TimeSpan.FromHours(Math.Max(1, runtime.Options.CacheHours)),
                IsComplete, cancellationToken))?.Value;
        if (baseline is null)
            return new(null, new ProviderFailure(ProviderFailureCodes.Unavailable, $"The regional reference yield for {mountingPlace} is not stored."), null);
        if (systemLossPercent == reference.SystemLossPercent) return new(baseline, null, baseline.Coverage) { FromReferenceConfiguration = true };

        // Y[m] = Y_ref[m] × (1 − L/100) / (1 − L_ref/100); annual = Σ months. ReferenceRequest keeps the PVGIS parameters actually used (L_ref).
        var factor = (1m - systemLossPercent / 100m) / (1m - reference.SystemLossPercent / 100m);
        var monthly = baseline.Monthly.Select(m => m with { SpecificYieldKwhPerKwp = m.SpecificYieldKwhPerKwp * factor }).ToList();
        return new(baseline with { Monthly = monthly, AnnualSpecificYieldKwhPerKwp = monthly.Sum(m => m.SpecificYieldKwhPerKwp) }, null, baseline.Coverage)
        {
            FromReferenceConfiguration = true,
            ReferenceLossFactor = factor,
        };
    }

    public async Task<RegionalPvResult> GetPvBaselineAsync(RegionalPvRequest request, CancellationToken cancellationToken)
    {
        if (runtime.Dataset is not { } dataset)
            return new(null, new ProviderFailure(RegionalFailureCodes.Disabled, "The regional solar baseline is disabled."), null);

        var key = PvKey(dataset, request);

        bool IsComplete(RegionalPvBaseline b) => RegionalBaselineValidation.IsCompletePv(b, dataset, ReferenceKwp);
        var cached = await _datasets.GetCachedAsync<RegionalPvBaseline>(key, cancellationToken);
        if (cached is not null)
        {
            _datasets.EnsureStored(key, PvgisDatasetKinds.RegionalPv, cached, IsComplete);
            return new(cached, null, cached.Coverage);
        }

        var cacheDuration = TimeSpan.FromHours(Math.Max(1, runtime.Options.CacheHours));
        var stored = await _datasets.LoadAsync<RegionalPvBaseline>(key, PvgisDatasetKinds.RegionalPv, cacheDuration, IsComplete, cancellationToken);
        if (stored is { Fresh: true })
        {
            await _datasets.CacheAsync(key, stored.Value, cacheDuration);
            return new(stored.Value, null, stored.Value.Coverage);
        }

        RegionalPvResult result;
        try
        {
            result = (RegionalPvResult)await SharedAsync(key, async (pv, _, budget, recovery) =>
            {
                var results = await FetchSamplesAsync("PVGIS", dataset.Samples, (sample, token) => EstimateSampleAsync(pv, sample, request, token), r => r.Failure,
                    budget, recovery);
                var baseline = RegionalAggregationCalculator.AggregatePv(results, ReferenceKwp, runtime.Options.MinCoveredWeightFraction, time.GetUtcNow(), out var coverage);
                if (baseline is null || baseline.Coverage.Quality != RegionalQualities.Complete)
                {
                    // The provider did not deliver every sample: the last valid complete aggregate (possibly stored meanwhile by another instance) wins.
                    var latest = await _datasets.LoadAsync<RegionalPvBaseline>(key, PvgisDatasetKinds.RegionalPv, cacheDuration, IsComplete, CancellationToken.None);
                    if (latest is not null)
                    {
                        var value = await _datasets.FallbackAsync(key, latest,
                            $"{coverage.SucceededSampleCount}/{coverage.SampleCount} samples; {FailureSummary(results.Select(r => r.Failure))}");
                        return new RegionalPvResult(value, null, value.Coverage);
                    }
                }
                if (baseline is null)
                {
                    logger.LogWarning("Regional PVGIS baseline unavailable: {Succeeded}/{Total} samples, covered weight {Covered}, missing {Missing} (failures: {Failures}).",
                        coverage.SucceededSampleCount, coverage.SampleCount, coverage.CoveredWeightFraction, string.Join(", ", coverage.MissingLocationIds),
                        FailureSummary(results.Select(r => r.Failure)));
                    var timedOut = results.Any(r => r.Failure?.Code == ProviderFailureCodes.Timeout);
                    return new RegionalPvResult(null, new ProviderFailure(timedOut ? ProviderFailureCodes.Timeout : RegionalFailureCodes.CoverageInsufficient,
                        $"Only {coverage.SucceededSampleCount} of {coverage.SampleCount} regional samples ({coverage.CoveredWeightFraction:P1} of the area) returned a PVGIS estimate."),
                        coverage);
                }
                if (baseline.Coverage.Quality == RegionalQualities.Complete && IsComplete(baseline) && results.Any(r => r.FromStoredFallback))
                {
                    // Complete only thanks to stored sample responses (PVGIS failed for some): correct, but not fresh. It is kept as the last valid
                    // aggregate, stored as already stale (so PVGIS is asked again next time, and a fresh result replaces it), and cached briefly.
                    logger.LogWarning("Regional PVGIS baseline completed from {Count} stored sample responses (PVGIS failed); stored as stale.",
                        results.Count(r => r.FromStoredFallback));
                    await _datasets.SaveAsync(key, PvgisDatasetKinds.RegionalPv, baseline, PersistentDatasetCache.FallbackCacheDuration,
                        storedAt: time.GetUtcNow() - cacheDuration);
                }
                else if (baseline.Coverage.Quality == RegionalQualities.Complete && IsComplete(baseline))
                    await _datasets.SaveAsync(key, PvgisDatasetKinds.RegionalPv, baseline, cacheDuration);
                else
                    logger.LogWarning("Regional PVGIS baseline degraded: {Succeeded}/{Total} samples, covered weight {Covered}, missing {Missing} (failures: {Failures}).",
                        coverage.SucceededSampleCount, coverage.SampleCount, coverage.CoveredWeightFraction, string.Join(", ", coverage.MissingLocationIds),
                        FailureSummary(results.Select(r => r.Failure)));
                return new RegionalPvResult(baseline, null, baseline.Coverage);
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && stored is not null)
        {
            // The caller's budget ended before the (shared) computation finished: the last valid stored aggregate answers now.
            var value = await _datasets.FallbackAsync(key, stored, ProviderFailureCodes.Timeout);
            return new(value, null, value.Coverage);
        }
        return result;
    }

    public async Task<RegionalClimateResult> GetClimateBaselineAsync(CancellationToken cancellationToken)
    {
        if (runtime.Dataset is not { } dataset)
            return new(null, new ProviderFailure(RegionalFailureCodes.Disabled, "The regional climate baseline is disabled."), null);

        var c = climate.Settings;
        var key = string.Join(':', "solar", "regional-climate", Constants.AlgorithmVersions.RegionalBaseline, dataset.DatasetKey, dataset.ManifestSha256[..16],
            c.ApiTag, $"{c.StartYear}-{c.EndYear}", c.Community, string.Join(',', c.Parameters), Inv(runtime.Options.MinCoveredWeightFraction));
        var cached = await TryGetAsync<RegionalClimateBaseline>(key, cancellationToken);
        if (cached is not null) return new(cached, null, cached.Coverage);

        return (RegionalClimateResult)await SharedAsync(key, async (_, nasa, budget, recovery) =>
        {
            var results = await FetchSamplesAsync("NASA POWER", dataset.Samples, (sample, token) => ClimateSampleAsync(nasa, sample, token), r => r.Failure,
                budget, recovery);
            var baseline = RegionalAggregationCalculator.AggregateClimate(results, runtime.Options.MinCoveredWeightFraction, time.GetUtcNow(), out var coverage);
            if (baseline is null)
            {
                logger.LogWarning("Regional NASA POWER baseline unavailable: {Succeeded}/{Total} samples, covered weight {Covered}, missing {Missing} (failures: {Failures}).",
                    coverage.SucceededSampleCount, coverage.SampleCount, coverage.CoveredWeightFraction, string.Join(", ", coverage.MissingLocationIds),
                    FailureSummary(results.Select(r => r.Failure)));
                var timedOut = results.Any(r => r.Failure?.Code == ProviderFailureCodes.Timeout);
                return new RegionalClimateResult(null, new ProviderFailure(timedOut ? ProviderFailureCodes.Timeout : RegionalFailureCodes.CoverageInsufficient,
                    $"Only {coverage.SucceededSampleCount} of {coverage.SampleCount} regional samples returned NASA POWER climatology."), coverage);
            }
            if (baseline.Coverage.Quality == RegionalQualities.Complete) await TrySetAsync(key, baseline);
            else
                logger.LogWarning("Regional NASA POWER baseline degraded: {Succeeded}/{Total} samples, covered weight {Covered}, missing {Missing}.",
                    coverage.SucceededSampleCount, coverage.SampleCount, coverage.CoveredWeightFraction, string.Join(", ", coverage.MissingLocationIds));
            return new RegionalClimateResult(baseline, null, baseline.Coverage);
        }, cancellationToken);
    }

    /// <summary>
    /// All samples through the provider gate, then the recovery of the few transiently missing ones (see
    /// <see cref="RegionalBaselineOptions.SampleRecoveryMaxSamples"/>). Results stay in sample order. A succeeded sample is never requested
    /// again (here, and across computations through the clients' per-sample cache); a missing sample is only ever a provider result or a failure,
    /// never a substitute value. Each recovery request runs under <paramref name="recovery"/>; if that deadline cuts it off, the earlier result
    /// stands. <paramref name="fetch"/> never throws for provider problems and reports an exhausted token as a timeout.
    /// </summary>
    private async Task<TResult[]> FetchSamplesAsync<TResult>(string provider, IReadOnlyList<RegionalSample> samples,
        Func<RegionalSample, CancellationToken, Task<TResult>> fetch, Func<TResult, ProviderFailure?> failureOf, CancellationToken budget,
        CancellationToken recovery)
    {
        var results = await Task.WhenAll(samples.Select(sample => fetch(sample, budget)));
        var options = runtime.Options;
        var delay = TimeSpan.FromMilliseconds(Math.Max(0, options.SampleRecoveryDelayMilliseconds));
        for (var round = 1; round <= options.SampleRecoveryRounds; round++)
        {
            // An exhausted budget is final: its timeouts are not provider errors and there is no time left to recover.
            if (budget.IsCancellationRequested || recovery.IsCancellationRequested) break;
            var retryable = Enumerable.Range(0, results.Length)
                .Where(i => failureOf(results[i]) is { } failure && IsTransient(failure))
                .OrderByDescending(i => samples[i].Weight).ThenBy(i => samples[i].LocationId, StringComparer.Ordinal)
                .ToList();
            if (retryable.Count == 0) break;
            if (retryable.Count > options.SampleRecoveryMaxSamples)
            {
                if (round == 1)
                    logger.LogWarning("Regional {Provider} baseline: {Count} samples failed transiently, more than the {Max} recovered per computation; not retried.",
                        provider, retryable.Count, options.SampleRecoveryMaxSamples);
                break;
            }

            try
            {
                await Task.Delay(delay, recovery);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var recovered = new List<string>();
            var attempted = new List<string>();
            foreach (var i in retryable)
            {
                if (recovery.IsCancellationRequested) break;
                var attempt = await fetch(samples[i], recovery);
                if (recovery.IsCancellationRequested) break;   // cut off by the recovery deadline: the earlier failure stands
                attempted.Add(samples[i].LocationId);
                results[i] = attempt;
                if (failureOf(attempt) is null) recovered.Add(samples[i].LocationId);
            }
            logger.LogInformation("Regional {Provider} baseline recovery round {Round}: recovered {Recovered} of {Attempted} missing samples ({RecoveredIds}).",
                provider, round, recovered.Count, attempted.Count, string.Join(", ", recovered));
            delay *= 2;
        }
        return results;
    }

    /// <summary>Failures worth one more request: the provider was unreachable, reset the connection, throttled, or an attempt timed out.</summary>
    private static bool IsTransient(ProviderFailure failure)
        => failure.Code is ProviderFailureCodes.Unavailable or ProviderFailureCodes.RateLimited or ProviderFailureCodes.Timeout;

    private static string FailureSummary(IEnumerable<ProviderFailure?> failures)
        => string.Join(", ", failures.Where(f => f is not null).GroupBy(f => f!.Code).Select(g => $"{g.Key}×{g.Count()}"));

    private async Task<RegionalPvSampleResult> EstimateSampleAsync(IPvEnergyEstimator pv, RegionalSample sample, RegionalPvRequest request, CancellationToken cancellationToken)
    {
        try
        {
            await runtime.PvgisGate.WaitAsync(cancellationToken);
            try
            {
                var result = await pv.EstimateAsync(new PvEnergyRequest(sample.Latitude, sample.Longitude, ReferenceKwp, request.SystemLossPercent,
                    request.TiltDegree, request.CompassAzimuthDegree, request.MountingPlace), cancellationToken);
                return new(sample, result.Estimate, result.Failure, result.FromStoredFallback);
            }
            finally
            {
                runtime.PvgisGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return new(sample, null, new ProviderFailure(ProviderFailureCodes.Timeout, "The provider time budget was exceeded."));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Unexpected PVGIS failure for regional sample {LocationId}.", sample.LocationId);
            return new(sample, null, new ProviderFailure(ProviderFailureCodes.Unavailable, "PVGIS failed unexpectedly."));
        }
    }

    private async Task<RegionalClimateSampleResult> ClimateSampleAsync(IClimateContextProvider nasa, RegionalSample sample, CancellationToken cancellationToken)
    {
        try
        {
            await runtime.NasaGate.WaitAsync(cancellationToken);
            try
            {
                var result = await nasa.GetMonthlyClimatologyAsync(sample.Latitude, sample.Longitude, cancellationToken);
                return new(sample, result.Context, result.Failure);
            }
            finally
            {
                runtime.NasaGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return new(sample, null, new ProviderFailure(ProviderFailureCodes.Timeout, "The provider time budget was exceeded."));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Unexpected NASA POWER failure for regional sample {LocationId}.", sample.LocationId);
            return new(sample, null, new ProviderFailure(ProviderFailureCodes.Unavailable, "NASA POWER failed unexpectedly."));
        }
    }

    /// <summary>
    /// Identical concurrent requests on this instance share one computation with its own budget
    /// (<see cref="RegionalBaselineOptions.ComputationBudgetSeconds"/>), independent of every caller; the entry is removed when it finishes
    /// (so a failure is recomputed next time). A caller's cancellation only stops that caller's wait.
    /// </summary>
    private async Task<object> SharedAsync(string key,
        Func<IPvEnergyEstimator, IClimateContextProvider, CancellationToken, CancellationToken, Task<object>> compute, CancellationToken cancellationToken)
    {
        Lazy<Task<object>>? candidate = null;
        // On the thread pool: the shared computation never depends on (or blocks) the first caller's synchronisation context.
        candidate = new Lazy<Task<object>>(() => Task.Run(async () =>
        {
            try
            {
                var span = TimeSpan.FromSeconds(Math.Clamp(runtime.Options.ComputationBudgetSeconds, 5, 120));
                using var budget = new CancellationTokenSource(span);
                // The recovery deadline: the same clock as the budget, ending a margin earlier.
                using var recovery = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
                var margin = TimeSpan.FromMilliseconds(Math.Clamp(runtime.Options.SampleRecoveryDeadlineMarginMilliseconds, 0, (int)span.TotalMilliseconds));
                recovery.CancelAfter(span - margin);
                if (scopes is null) return await compute(pvgis, climate, budget.Token, recovery.Token).ConfigureAwait(false);
                await using var scope = scopes.CreateAsyncScope();
                return await compute(scope.ServiceProvider.GetRequiredService<IPvEnergyEstimator>(),
                    scope.ServiceProvider.GetRequiredService<IClimateContextProvider>(), budget.Token, recovery.Token).ConfigureAwait(false);
            }
            finally
            {
                runtime.InFlight.TryRemove(new KeyValuePair<string, Lazy<Task<object>>>(key, candidate!));
            }
        }), LazyThreadSafetyMode.ExecutionAndPublication);
        var flight = runtime.InFlight.GetOrAdd(key, candidate);
        return await flight.Value.WaitAsync(cancellationToken);
    }

    private async Task<T?> TryGetAsync<T>(string key, CancellationToken cancellationToken) where T : class
    {
        try
        {
            return await cache.GetAsync<T>(key, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Regional baseline cache read failed.");
            return null;
        }
    }

    /// <summary>Stores a COMPLETE aggregate; never with the budget token, so an expiring budget cannot discard (or cancel) a result already computed.</summary>
    private async Task TrySetAsync<T>(string key, T value)
    {
        try
        {
            await cache.SetAsync(key, value, TimeSpan.FromHours(Math.Max(1, runtime.Options.CacheHours)), CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Regional baseline cache write failed.");
        }
    }

    private static string Inv(decimal value) => (value / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
}
