using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartSolar.Modules.SolarSimulation.Energy;
using SmartSolar.Modules.SolarSimulation.Entities;

namespace SmartSolar.Infrastructure.Persistence.Configurations.SolarSimulation;

/// <summary>Durable valid PVGIS datasets, one row per complete-configuration cache key. Standalone (no foreign keys).</summary>
public sealed class PvgisDatasetSnapshotConfiguration : IEntityTypeConfiguration<PvgisDatasetSnapshot>
{
    public void Configure(EntityTypeBuilder<PvgisDatasetSnapshot> builder)
    {
        builder.ToTable("pvgis_dataset_snapshot", table =>
        {
            table.HasCheckConstraint("ck_pvgis_dataset_snapshot_kind",
                $"kind IN ('{PvgisDatasetKinds.RegionalPv}', '{PvgisDatasetKinds.Pvcalc}', '{PvgisDatasetKinds.Hourly}')");
            table.HasCheckConstraint("ck_pvgis_dataset_snapshot_payload_sha256_length", "length(payload_sha256) = 64");
        });

        builder.HasKey(x => x.CacheKey).HasName("pk_pvgis_dataset_snapshot");

        builder.Property(x => x.CacheKey).HasColumnName("cache_key").HasMaxLength(512);
        builder.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(16).IsRequired();
        builder.Property(x => x.Payload).HasColumnName("payload").IsRequired();
        builder.Property(x => x.PayloadSha256).HasColumnName("payload_sha256").HasMaxLength(64).IsRequired();
        builder.Property(x => x.StoredAt).HasColumnName("stored_at").IsRequired();
    }
}
