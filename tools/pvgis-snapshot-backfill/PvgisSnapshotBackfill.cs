using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SmartSolar.Infrastructure.ExternalProviders;
using SmartSolar.Infrastructure.Persistence;
using SmartSolar.Modules.Common.Caching;
using SmartSolar.Modules.SolarSimulation.Constants;
using SmartSolar.Modules.SolarSimulation.Energy;
using SmartSolar.Modules.SolarSimulation.Entities;
using SmartSolar.Modules.SolarSimulation.Regional;
using StackExchange.Redis;

namespace SmartSolar.Tools.PvgisSnapshotBackfill;

/// <summary>One scanned Redis entry and what the backfill did (or, in a dry run, would do) with it.</summary>
public sealed record BackfillEntry(string Kind, string CacheKey, TimeSpan? RemainingTtl, DateTimeOffset? StoredAt, string Action, string? Note);

public sealed record BackfillReport(bool Applied, IReadOnlyList<BackfillEntry> Entries, IReadOnlyDictionary<string, int> StoredRowsByKind)
{
    public bool Failed => Entries.Any(e => e.Action == BackfillActions.VerificationFailed);
}

public static class BackfillActions
{
    public const string WouldImport = "WOULD_IMPORT";
    public const string Imported = "IMPORTED";
    public const string KeptStoredRow = "KEPT_STORED_ROW_AS_NEW_OR_NEWER";
    public const string KeptInvalidStoredRow = "KEPT_STORED_ROW_FAILING_VALIDATION";
    public const string SkippedInvalid = "SKIPPED_INVALID";
    public const string SkippedNotReadByThisApi = "SKIPPED_NOT_READ_BY_THIS_API";
    public const string SkippedUnsupported = "SKIPPED_UNSUPPORTED_ENTRY";
    public const string SkippedExpired = "SKIPPED_EXPIRED";
    public const string VerificationFailed = "FAILED_VERIFICATION";
}

/// <summary>
/// One-time copy of the valid PVGIS datasets the API cached in Redis (before <c>pvgis_dataset_snapshot</c> existed) into that table, through
/// the API's own code: <see cref="ICacheStore"/> deserialization, <see cref="PvgisDatasetValidation"/> / <see cref="RegionalBaselineValidation"/>,
/// <see cref="PersistentDatasetCache.Create{T}"/> (payload JSON + SHA-256) and <see cref="PvgisDatasetSnapshotStore"/> (gzip).
/// <list type="bullet">
/// <item>Redis is only read: SCAN, TYPE, HMGET, PTTL (an entry with sliding expiration, which a read would extend, is skipped).</item>
/// <item>The exact cache key and the cached JSON are kept: an entry whose re-serialized value differs from the cached bytes is skipped.</item>
/// <item>Original freshness: stored_at = the entry's absolute expiry − the cache duration it was written with (CacheHours).</item>
/// <item>Only entries the running API would read (same provider version, technology, horizon, regional dataset and threshold), whose payload
/// matches every parameter of the key and passes validation (regional: COMPLETE).</item>
/// <item>A stored row is replaced only when older (one atomic statement); a stored row failing validation is left for review.</item>
/// </list>
/// </summary>
public sealed class PvgisSnapshotBackfill(IServiceProvider services, string instanceName, RegionalBaselineOptions regionalOptions, RegionalDataset? dataset,
    TimeProvider time)
{
    private static readonly (string Kind, string Prefix)[] Families =
    [
        (PvgisDatasetKinds.Hourly, "solar:pvgis-hourly:"),
        (PvgisDatasetKinds.Pvcalc, "solar:pvgis:"),
        (PvgisDatasetKinds.RegionalPv, "solar:regional-pv:"),
    ];

    private readonly IConnectionMultiplexer _redis = services.GetRequiredService<IConnectionMultiplexer>();
    private readonly ICacheStore _cache = services.GetRequiredService<ICacheStore>();
    private readonly PvgisDatasetSnapshotStore _store = (PvgisDatasetSnapshotStore)services.GetRequiredService<IPvgisDatasetStore>();
    private readonly PvgisOptions _pvgis = services.GetRequiredService<IOptions<PvgisOptions>>().Value;

    public async Task<BackfillReport> RunAsync(bool apply, CancellationToken cancellationToken)
    {
        var entries = new List<BackfillEntry>();
        foreach (var (kind, key) in await ScanAsync())
        {
            cancellationToken.ThrowIfCancellationRequested();
            entries.Add(kind switch
            {
                PvgisDatasetKinds.Pvcalc => await ProcessAsync<PvEnergyEstimate>(kind, key, apply, CheckEstimate, cancellationToken),
                PvgisDatasetKinds.Hourly => await ProcessAsync<PvHourlySeries>(kind, key, apply, CheckHourly, cancellationToken),
                _ => await ProcessAsync<RegionalPvBaseline>(kind, key, apply, CheckRegional, cancellationToken),
            });
        }
        return new BackfillReport(apply, entries, await CountStoredRowsAsync(cancellationToken));
    }

    /// <summary>Every key of the three dataset families under this API's Redis instance prefix (SCAN on each primary), without the prefix.</summary>
    private async Task<List<(string Kind, string Key)>> ScanAsync()
    {
        var database = _redis.GetDatabase();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var endpoint in _redis.GetEndPoints())
        {
            var server = _redis.GetServer(endpoint);
            if (!server.IsConnected || server.IsReplica) continue;
            foreach (var prefix in new[] { "solar:pvgis*", "solar:regional-pv:*" })
                await foreach (var raw in server.KeysAsync(database.Database, GlobEscape(instanceName) + prefix, pageSize: 250))
                    found.Add(((string)raw!)[instanceName.Length..]);
        }
        return found.Select(k => (Families.FirstOrDefault(f => k.StartsWith(f.Prefix, StringComparison.Ordinal)).Kind, k))
            .Where(x => x.Kind is not null).Select(x => (x.Kind!, x.k)).ToList();
    }

    private async Task<BackfillEntry> ProcessAsync<T>(string kind, string key, bool apply, Func<string, T, Check> check, CancellationToken cancellationToken)
        where T : class
    {
        var database = _redis.GetDatabase();
        RedisKey raw = instanceName + key;
        var type = await database.KeyTypeAsync(raw);
        if (type == RedisType.None) return new(kind, key, null, null, BackfillActions.SkippedExpired, null);
        if (type != RedisType.Hash) return new(kind, key, null, null, BackfillActions.SkippedUnsupported, $"Redis type {type}, not a cache entry");

        var fields = await database.HashGetAsync(raw, ["absexp", "sldexp", "data"]);
        var ttl = await database.KeyTimeToLiveAsync(raw);
        if (fields[2].IsNull) return new(kind, key, ttl, null, BackfillActions.SkippedExpired, null);
        if (!fields[1].IsNull && (long)fields[1] != -1)
            return new(kind, key, ttl, null, BackfillActions.SkippedUnsupported, "sliding expiration (a read would extend it)");
        var cachedJson = (string)fields[2]!;

        T? value;
        try
        {
            value = await _cache.GetAsync<T>(key, cancellationToken);   // the API's own deserialization
        }
        catch (JsonException ex)
        {
            return new(kind, key, ttl, null, BackfillActions.SkippedInvalid, $"unreadable JSON: {ex.Message}");
        }
        if (value is null) return new(kind, key, ttl, null, BackfillActions.SkippedExpired, "gone during the read");
        var dataset = PersistentDatasetCache.Create(key, kind, value, OriginalStoredAt(kind, fields[0], out var timeNote));
        if (dataset.PayloadJson != cachedJson)
            return new(kind, key, ttl, null, BackfillActions.SkippedInvalid, "the value changed during the read or does not re-serialize to the cached bytes; re-run");

        var verdict = check(key, value);
        if (verdict.Action is not null) return new(kind, key, ttl, dataset.StoredAt, verdict.Action, verdict.Note);
        bool IsValid(T v) => check(key, v).Action is null;

        var existing = await _store.FindAsync(key, cancellationToken);
        if (existing is not null && PersistentDatasetCache.Read<T>(existing, key, kind, IsValid) is null)
            return new(kind, key, ttl, dataset.StoredAt, BackfillActions.KeptInvalidStoredRow, $"stored row from {existing.StoredAt:O} fails validation; review it");
        if (existing is not null && existing.StoredAt >= dataset.StoredAt)
            return new(kind, key, ttl, dataset.StoredAt, BackfillActions.KeptStoredRow, $"stored row from {existing.StoredAt:O}");
        var note = Join(timeNote, existing is null ? null : $"replaces the older stored row from {existing.StoredAt:O}");
        if (!apply) return new(kind, key, ttl, dataset.StoredAt, BackfillActions.WouldImport, note);

        if (!await _store.SaveIfNewerAsync(dataset, cancellationToken))
            return new(kind, key, ttl, dataset.StoredAt, BackfillActions.KeptStoredRow, "a row as new or newer was stored meanwhile");
        var back = await _store.FindAsync(key, cancellationToken);
        var verified = back is not null && back.PayloadJson == cachedJson && back.PayloadSha256 == dataset.PayloadSha256 && back.StoredAt == dataset.StoredAt
                       && back.Kind == kind && PersistentDatasetCache.Read<T>(back, key, kind, IsValid) is not null;
        return new(kind, key, ttl, dataset.StoredAt, verified ? BackfillActions.Imported : BackfillActions.VerificationFailed, note);
    }

    /// <summary>
    /// When the cached response was written: its absolute expiry (IDistributedCache "absexp", UTC ticks) minus the duration the API caches this
    /// kind for. PostgreSQL keeps microseconds, so the time is truncated to them (a re-run then sees the row as equally new).
    /// </summary>
    private DateTimeOffset OriginalStoredAt(string kind, RedisValue absoluteExpiry, out string? note)
    {
        var duration = kind == PvgisDatasetKinds.RegionalPv
            ? TimeSpan.FromHours(Math.Max(1, regionalOptions.CacheHours))
            : TimeSpan.FromHours(_pvgis.CacheHours);
        var now = time.GetUtcNow();
        DateTimeOffset storedAt;
        note = null;
        if (absoluteExpiry.IsNull || (long)absoluteExpiry == -1)
        {
            storedAt = now - duration;
            note = "no expiry recorded: stored as already stale";
        }
        else
        {
            storedAt = new DateTimeOffset((long)absoluteExpiry, TimeSpan.Zero) - duration;
            if (storedAt > now)
            {
                storedAt = now;
                note = "expiry beyond the configured cache duration: stored as written now";
            }
        }
        return new DateTimeOffset(storedAt.UtcTicks - storedAt.UtcTicks % 10, TimeSpan.Zero);
    }

    private readonly record struct Check(string? Action, string? Note)
    {
        public static readonly Check Ok = new(null, null);
        public static Check Invalid(string note) => new(BackfillActions.SkippedInvalid, note);
        public static Check NotRead(string note) => new(BackfillActions.SkippedNotReadByThisApi, note);
    }

    // solar:pvgis:{version}:{lat}:{lon}:{kWp}:{loss}:{tilt}:{aspect}:{mounting}:{technology}:{h0|h1}
    private Check CheckEstimate(string key, PvEnergyEstimate value)
    {
        var s = key.Split(':');
        if (s.Length != 12) return Check.NotRead("unexpected key shape");
        if (ProviderMismatch(s[2], s[10], s[11]) is { } notRead) return Check.NotRead(notRead);
        if (!PvgisDatasetValidation.IsValidEstimate(value)) return Check.Invalid("not a complete PVcalc estimate (12 months, non-negative)");
        return ParametersMatch(value.Provider, s[2..10]) ?? Check.Ok;
    }

    // solar:pvgis-hourly:{version}:{lat}:{lon}:{kWp}:{loss}:{tilt}:{aspect}:{mounting}:{technology}:{h0|h1}:{start}-{end}
    private Check CheckHourly(string key, PvHourlySeries value)
    {
        var s = key.Split(':');
        if (s.Length != 13) return Check.NotRead("unexpected key shape");
        if (ProviderMismatch(s[2], s[10], s[11]) is { } notRead) return Check.NotRead(notRead);
        var years = s[12].Split('-');
        if (years.Length != 2 || !int.TryParse(years[0], NumberStyles.None, CultureInfo.InvariantCulture, out var start)
            || !int.TryParse(years[1], NumberStyles.None, CultureInfo.InvariantCulture, out var end))
            return Check.NotRead("unexpected year range");
        if (!PvgisDatasetValidation.IsValidHourly(value, start, end)) return Check.Invalid($"not a valid hourly series for {start}-{end}");
        return ParametersMatch(value.Provider, s[2..10]) ?? Check.Ok;
    }

    // solar:regional-pv:{algorithm}:{dataset}:{manifest16}:{version}:{technology}:{h0|h1}:{loss}:{tilt}:{aspect}:{mounting}:{minCovered}
    private Check CheckRegional(string key, RegionalPvBaseline value)
    {
        if (dataset is null) return Check.NotRead("the regional baseline is disabled in this configuration");
        var prefix = string.Join(':', "solar", "regional-pv", AlgorithmVersions.RegionalBaseline, dataset.DatasetKey, dataset.ManifestSha256[..16],
            _pvgis.ProviderVersion, _pvgis.Technology, _pvgis.UseHorizon ? "h1" : "h0") + ":";
        if (!key.StartsWith(prefix, StringComparison.Ordinal) || !key.EndsWith(":" + Inv(regionalOptions.MinCoveredWeightFraction), StringComparison.Ordinal))
            return Check.NotRead("another algorithm version, regional dataset, provider setting or coverage threshold");
        if (!RegionalBaselineValidation.IsCompletePv(value, dataset, RegionalSolarBaselineProvider.ReferenceKwp))
            return Check.Invalid("not a COMPLETE regional aggregate of the current dataset");
        var r = value.ReferenceRequest;
        var expected = prefix + string.Join(':', Inv(r.SystemLossPercent), Inv(r.AngleSentDegree), Inv(r.AspectSentDegree), r.MountingPlace,
            Inv(regionalOptions.MinCoveredWeightFraction));
        if (r.Provider != "PVGIS" || r.ProviderVersion != _pvgis.ProviderVersion || key != expected)
            return Check.Invalid("the aggregate's reference configuration does not match its key");
        return Check.Ok;
    }

    private string? ProviderMismatch(string version, string technology, string horizon)
        => version == _pvgis.ProviderVersion && technology == _pvgis.Technology && horizon == (_pvgis.UseHorizon ? "h1" : "h0")
            ? null
            : "another PVGIS version, technology or horizon setting";

    /// <summary>The payload's provider metadata must carry exactly the parameters of its key (version, kWp, loss, tilt, aspect, mounting).</summary>
    private static Check? ParametersMatch(PvProviderMetadata p, string[] s)
    {
        if (!decimal.TryParse(s[1], NumberStyles.Float, CultureInfo.InvariantCulture, out _) || !decimal.TryParse(s[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            return Check.NotRead("unexpected coordinates");
        if (p.Provider != "PVGIS" || p.ProviderVersion != s[0] || Inv(p.PeakPowerKwp) != s[3] || Inv(p.SystemLossPercent) != s[4]
            || Inv(p.AngleSentDegree) != s[5] || Inv(p.AspectSentDegree) != s[6] || p.MountingPlace != s[7])
            return Check.Invalid("the payload's PVGIS parameters do not match its key");
        return null;
    }

    private async Task<IReadOnlyDictionary<string, int>> CountStoredRowsAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Set<PvgisDatasetSnapshot>().AsNoTracking().GroupBy(x => x.Kind).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
    }

    /// <summary>The API's decimal formatting in cache keys (JsonReading.Invariant / RegionalSolarBaselineProvider.Inv).</summary>
    private static string Inv(decimal value) => (value / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);

    private static string GlobEscape(string value)
        => string.Concat(value.Select(c => c is '*' or '?' or '[' or ']' or '\\' ? "\\" + c : c.ToString()));

    private static string? Join(params string?[] notes) => notes.Any(n => n is not null) ? string.Join("; ", notes.Where(n => n is not null)) : null;
}
