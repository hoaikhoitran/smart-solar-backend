using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SmartSolar.Modules.Common.Caching;

namespace SmartSolar.Modules.SolarSimulation.Energy;

public static class PvgisDatasetKinds
{
    /// <summary>A COMPLETE regional (area-weighted) PVGIS aggregate.</summary>
    public const string RegionalPv = "REGIONAL_PV";

    /// <summary>One PVGIS PVcalc response (monthly energy).</summary>
    public const string Pvcalc = "PVCALC";

    /// <summary>One PVGIS seriescalc response (hourly series used by the shading analysis).</summary>
    public const string Hourly = "HOURLY";
}

/// <summary>A valid PVGIS dataset as stored, keyed by the complete configuration (the same key as its shared-cache entry).</summary>
public sealed record PvgisDataset(string CacheKey, string Kind, string PayloadJson, string PayloadSha256, DateTimeOffset StoredAt);

/// <summary>Durable store of valid PVGIS datasets (PostgreSQL). Implementations may throw; callers treat a failure as a miss.</summary>
public interface IPvgisDatasetStore
{
    Task<PvgisDataset?> FindAsync(string cacheKey, CancellationToken cancellationToken);

    /// <summary>Inserts the dataset, or replaces the stored one with the same key (callers only ever pass a valid dataset).</summary>
    Task SaveAsync(PvgisDataset dataset, CancellationToken cancellationToken);
}

/// <summary>Validity rules of stored PVGIS datasets: a stored value is used only when it passes them; nothing is repaired or filled in.</summary>
public static class PvgisDatasetValidation
{
    public static bool IsValidEstimate(PvEnergyEstimate? e)
        => e is { Provider: not null, Monthly.Count: 12 } && e.AnnualEnergyKwh >= 0
           && e.Monthly.All(m => m is { EnergyKwh: >= 0, Month: >= 1 and <= 12 }) && e.Monthly.Select(m => m.Month).Distinct().Count() == 12;

    public static bool IsValidHourly(PvHourlySeries? s, int startYear, int endYear)
        => s is { Provider: not null, Records.Count: > 0 }
           && s.Records.All(r => r is not null && r.PowerW >= 0 && r.BeamW >= 0 && r.DiffuseW >= 0 && r.ReflectedW >= 0
                                 && double.IsFinite(r.PowerW) && double.IsFinite(r.BeamW) && double.IsFinite(r.DiffuseW) && double.IsFinite(r.ReflectedW)
                                 && double.IsFinite(r.SunHeightDegree) && r.HourStartUtc.Year >= startYear && r.HourStartUtc.Year <= endYear);
}

/// <summary>
/// Shared cache (Redis) in front of the durable PVGIS dataset store (PostgreSQL). Read: the shared cache, then a stored dataset that is still
/// fresh (younger than the shared-cache duration, so PVGIS is consulted again exactly as often as before); otherwise PVGIS. A successful,
/// valid response goes to both. When PVGIS fails, times out or the caller's budget ends, the last valid stored dataset of the same key is used
/// (however old); without one the failure stands. Only valid datasets are ever written, so a failure never replaces stored data.
/// </summary>
public sealed class PersistentDatasetCache(ICacheStore cache, IPvgisDatasetStore? store, TimeProvider time, ILogger logger)
{
    /// <summary>How long a stored dataset served after a provider failure stays in the shared cache before PVGIS is tried again.</summary>
    public static readonly TimeSpan FallbackCacheDuration = TimeSpan.FromMinutes(30);

    /// <summary>Upper bound of one shared-cache or store read: a hanging Redis or PostgreSQL is a miss after this, never a stalled request.</summary>
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Upper bound of one shared-cache or store write (a failed write is only logged).</summary>
    public static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(10);

    public sealed record Stored<T>(T Value, bool Fresh, DateTimeOffset StoredAt);

    public async Task<T?> GetCachedAsync<T>(string key, CancellationToken cancellationToken) where T : class
    {
        try
        {
            return await cache.GetAsync<T>(key, cancellationToken).WaitAsync(ReadTimeout, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Shared cache read failed or timed out for key {CacheKey}.", key);
            return null;
        }
    }

    /// <summary>The stored dataset of this key and kind when it passes validation (hash, key, kind, <paramref name="isValid"/>); otherwise null.</summary>
    public async Task<Stored<T>?> LoadAsync<T>(string key, string kind, TimeSpan freshness, Func<T, bool> isValid, CancellationToken cancellationToken)
        where T : class
    {
        if (store is null) return null;
        PvgisDataset? dataset;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ReadTimeout);
            dataset = await store.FindAsync(key, timeout.Token).WaitAsync(ReadTimeout, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "PVGIS dataset store read failed or timed out for key {CacheKey}.", key);
            return null;
        }
        if (dataset is null) return null;

        var value = Read(dataset, key, kind, isValid);
        if (value is null)
        {
            logger.LogWarning("Stored PVGIS dataset {CacheKey} failed validation and was ignored.", key);
            return null;
        }
        return new Stored<T>(value, dataset.StoredAt + freshness > time.GetUtcNow(), dataset.StoredAt);
    }

    /// <summary>
    /// Writes a valid dataset to the shared cache and the store. Off the request path: the write starts now and completes in the background
    /// (bounded by <see cref="WriteTimeout"/>, never with a caller's token); a slow or failing Redis / PostgreSQL never delays the response,
    /// and a failure is only logged. <paramref name="storedAt"/> overrides the stored time (a dataset built from stale data is stored as stale).
    /// </summary>
    public Task SaveAsync<T>(string key, string kind, T value, TimeSpan cacheDuration, DateTimeOffset? storedAt = null)
    {
        _ = WriteAsync(key, kind, value, cacheDuration, storedAt);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Copies a valid shared-cache hit into the store when the store does not hold that key yet (for example entries cached before the store
    /// existed), so the last valid dataset survives the shared-cache expiry. Off the request path; each key is checked once per process.
    /// </summary>
    public void EnsureStored<T>(string key, string kind, T value, Func<T, bool> isValid)
    {
        if (store is null || !isValid(value)) return;
        if (EnsuredKeys.Count > 20_000) EnsuredKeys.Clear();
        if (!EnsuredKeys.TryAdd(key, 0)) return;
        _ = EnsureStoredAsync(key, kind, value);
    }

    private static readonly ConcurrentDictionary<string, byte> EnsuredKeys = new(StringComparer.Ordinal);

    private async Task EnsureStoredAsync<T>(string key, string kind, T value)
    {
        try
        {
            using var timeout = new CancellationTokenSource(WriteTimeout);
            if (await store!.FindAsync(key, timeout.Token).WaitAsync(WriteTimeout) is not null) return;
            await store.SaveAsync(Create(key, kind, value, time.GetUtcNow()), timeout.Token).WaitAsync(WriteTimeout);
        }
        catch (Exception ex)
        {
            EnsuredKeys.TryRemove(key, out _);
            logger.LogWarning(ex, "Copying the cached PVGIS dataset {CacheKey} to the store failed.", key);
        }
    }

    /// <summary>Writes to the shared cache only; off the request path like <see cref="SaveAsync{T}"/>.</summary>
    public Task CacheAsync<T>(string key, T value, TimeSpan duration)
    {
        _ = SetCacheAsync(key, value, duration);
        return Task.CompletedTask;
    }

    private async Task WriteAsync<T>(string key, string kind, T value, TimeSpan cacheDuration, DateTimeOffset? storedAt)
    {
        await SetCacheAsync(key, value, cacheDuration);
        if (store is null) return;
        try
        {
            using var timeout = new CancellationTokenSource(WriteTimeout);
            await store.SaveAsync(Create(key, kind, value, storedAt ?? time.GetUtcNow()), timeout.Token).WaitAsync(WriteTimeout);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "PVGIS dataset store write failed or timed out for key {CacheKey}.", key);
        }
    }

    private async Task SetCacheAsync<T>(string key, T value, TimeSpan duration)
    {
        try
        {
            await cache.SetAsync(key, value, duration, CancellationToken.None).WaitAsync(WriteTimeout);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Shared cache write failed or timed out for key {CacheKey}.", key);
        }
    }

    /// <summary>Serves a stored dataset after a provider failure; it is kept in the shared cache only briefly, so PVGIS is tried again soon.</summary>
    public async Task<T> FallbackAsync<T>(string key, Stored<T> stored, string? failureCode)
    {
        logger.LogWarning("PVGIS failed ({FailureCode}) for {CacheKey}; serving the last valid stored dataset from {StoredAt:O}.", failureCode, key, stored.StoredAt);
        await CacheAsync(key, stored.Value, FallbackCacheDuration);
        return stored.Value;
    }

    public static PvgisDataset Create<T>(string key, string kind, T value, DateTimeOffset storedAt)
    {
        var json = JsonSerializer.Serialize(value);
        return new PvgisDataset(key, kind, json, Sha256(json), storedAt);
    }

    public static T? Read<T>(PvgisDataset? dataset, string key, string kind, Func<T, bool> isValid) where T : class
    {
        if (dataset is null || dataset.CacheKey != key || dataset.Kind != kind || string.IsNullOrEmpty(dataset.PayloadJson)
            || dataset.PayloadSha256 != Sha256(dataset.PayloadJson))
            return null;
        try
        {
            return JsonSerializer.Deserialize<T>(dataset.PayloadJson) is { } value && isValid(value) ? value : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Sha256(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
