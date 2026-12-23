using System.Collections.Concurrent;
using SmartSolar.Modules.SolarSimulation.Energy;

namespace SmartSolar.Tests.TestSupport;

/// <summary>In-memory durable PVGIS dataset store (the PostgreSQL table's stand-in). Can fail like an outage, hide rows, and age them.</summary>
public sealed class FakePvgisDatasetStore : IPvgisDatasetStore
{
    public readonly ConcurrentDictionary<string, PvgisDataset> Rows = new();
    public int Saves;
    public int Finds;
    public bool Fail;

    /// <summary>The first N reads miss (a row written meanwhile by another instance).</summary>
    public int HideForFinds;

    public Task<PvgisDataset?> FindAsync(string cacheKey, CancellationToken cancellationToken)
    {
        if (Fail) throw new InvalidOperationException("database unavailable");
        var n = Interlocked.Increment(ref Finds);
        return Task.FromResult(n <= HideForFinds ? null : Rows.GetValueOrDefault(cacheKey));
    }

    public Task SaveAsync(PvgisDataset dataset, CancellationToken cancellationToken)
    {
        if (Fail) throw new InvalidOperationException("database unavailable");
        Interlocked.Increment(ref Saves);
        Rows[dataset.CacheKey] = dataset;
        return Task.CompletedTask;
    }

    /// <summary>Makes every stored row older than the freshness window (PVGIS is then consulted first; the rows stay the fallback).</summary>
    public void AgeAll(TimeSpan by)
    {
        foreach (var (key, row) in Rows) Rows[key] = row with { StoredAt = row.StoredAt - by };
    }

    public IEnumerable<PvgisDataset> OfKind(string kind) => Rows.Values.Where(r => r.Kind == kind);
}
