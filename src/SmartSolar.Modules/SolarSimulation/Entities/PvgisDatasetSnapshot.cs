namespace SmartSolar.Modules.SolarSimulation.Entities;

/// <summary>
/// Durable copy of one valid PVGIS dataset (table <c>pvgis_dataset_snapshot</c>): a PVcalc response, a seriescalc (hourly) response or a COMPLETE
/// regional aggregate, keyed by the same complete-configuration key as its shared-cache entry. It survives a cache eviction or restart and is the
/// last valid dataset used when PVGIS fails. <see cref="Payload"/> is the gzip-compressed UTF-8 JSON; <see cref="PayloadSha256"/> is the SHA-256
/// of that JSON, checked before use.
/// </summary>
public sealed class PvgisDatasetSnapshot
{
    public string CacheKey { get; set; } = null!;

    /// <summary><see cref="Energy.PvgisDatasetKinds"/>.</summary>
    public string Kind { get; set; } = null!;

    public byte[] Payload { get; set; } = null!;
    public string PayloadSha256 { get; set; } = null!;
    public DateTimeOffset StoredAt { get; set; }
}
