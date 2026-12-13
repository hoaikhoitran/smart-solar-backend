using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartSolar.Modules.AdministrativeUnits;

namespace SmartSolar.Infrastructure.Persistence.Configurations.AdministrativeUnits;

// Official administrative catalog (reference data, written only by the controlled CLI import `admin-catalog import`).
// Codes are text (leading zeros are significant); their digit formats are checked in the database with portable expressions
// (see AdministrativeCatalogSql) and again by the application.

public sealed class AdministrativeProvinceConfiguration : IEntityTypeConfiguration<AdministrativeProvince>
{
    public void Configure(EntityTypeBuilder<AdministrativeProvince> builder)
    {
        builder.ToTable("administrative_province", t =>
        {
            t.HasCheckConstraint("ck_administrative_province_code", AdministrativeCatalogSql.DigitsCheck("code", 2));
            t.HasCheckConstraint("ck_administrative_province_unit_type",
                $"unit_type IN ({AdministrativeCatalogSql.List(ProvinceUnitTypes.All)})");
            t.HasCheckConstraint("ck_administrative_province_validity", "valid_to IS NULL OR valid_to > valid_from");
        });
        builder.HasKey(x => x.Code);
        builder.Property(x => x.Code).HasColumnName("code").HasMaxLength(2).ValueGeneratedNever();
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
        builder.Property(x => x.UnitType).HasColumnName("unit_type").HasMaxLength(20).IsRequired();
        builder.Property(x => x.ValidFrom).HasColumnName("valid_from").IsRequired();
        builder.Property(x => x.ValidTo).HasColumnName("valid_to").IsRequired(false);
        builder.Property(x => x.DatasetKey).HasColumnName("dataset_key").HasMaxLength(100).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
    }
}

public sealed class AdministrativeCommuneConfiguration : IEntityTypeConfiguration<AdministrativeCommune>
{
    public void Configure(EntityTypeBuilder<AdministrativeCommune> builder)
    {
        builder.ToTable("administrative_commune", t =>
        {
            t.HasCheckConstraint("ck_administrative_commune_code", AdministrativeCatalogSql.DigitsCheck("code", 5));
            t.HasCheckConstraint("ck_administrative_commune_unit_type", $"unit_type IN ({AdministrativeCatalogSql.List(CommuneUnitTypes.All)})");
            t.HasCheckConstraint("ck_administrative_commune_validity", "valid_to IS NULL OR valid_to > valid_from");
            // A reference point is all three values (latitude, longitude, source) or none, inside the WGS 84 range.
            t.HasCheckConstraint("ck_administrative_commune_reference_point",
                "(reference_latitude IS NULL) = (reference_longitude IS NULL) AND (reference_latitude IS NULL) = (reference_point_source IS NULL) "
                + "AND (reference_latitude IS NULL OR (reference_latitude BETWEEN -90 AND 90 AND reference_longitude BETWEEN -180 AND 180))");
        });
        builder.HasKey(x => x.Code);
        builder.Property(x => x.Code).HasColumnName("code").HasMaxLength(5).ValueGeneratedNever();
        builder.Property(x => x.ProvinceCode).HasColumnName("province_code").HasMaxLength(2).IsRequired();
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
        builder.Property(x => x.SearchName).HasColumnName("search_name").HasMaxLength(150).IsRequired();
        builder.Property(x => x.UnitType).HasColumnName("unit_type").HasMaxLength(20).IsRequired();
        builder.Property(x => x.ValidFrom).HasColumnName("valid_from").IsRequired();
        builder.Property(x => x.ValidTo).HasColumnName("valid_to").IsRequired(false);
        builder.Property(x => x.DatasetKey).HasColumnName("dataset_key").HasMaxLength(100).IsRequired();
        builder.Property(x => x.ReferenceLatitude).HasColumnName("reference_latitude").HasPrecision(9, 6);
        builder.Property(x => x.ReferenceLongitude).HasColumnName("reference_longitude").HasPrecision(9, 6);
        builder.Property(x => x.ReferencePointSource).HasColumnName("reference_point_source").HasMaxLength(300);
        // FK target of property_site (province_code, commune_code): a site can only reference a commune of its own province.
        builder.HasAlternateKey(x => new { x.ProvinceCode, x.Code }).HasName("ux_administrative_commune_province_code");
        builder.HasIndex(x => new { x.ProvinceCode, x.Name }).HasDatabaseName("ix_administrative_commune_province_name");
        builder.HasIndex(x => new { x.ProvinceCode, x.SearchName }).HasDatabaseName("ix_administrative_commune_province_search_name");
        builder.HasOne<AdministrativeProvince>().WithMany().HasForeignKey(x => x.ProvinceCode).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_administrative_commune_province");
    }
}

// 2026-12-14: administrative_legacy_commune_map and administrative_catalog_import were removed (current catalog only).

/// <summary>Portable SQL fragments for the catalog check constraints (PostgreSQL and the SQLite test database).</summary>
internal static class AdministrativeCatalogSql
{
    /// <summary>
    /// Exactly <paramref name="length"/> ASCII digits: the length, and no character outside 0–9 (each position compared with
    /// BETWEEN '0' AND '9' through substr, which both providers support). Leading zeros are kept because the column is text.
    /// </summary>
    public static string DigitsCheck(string column, int length)
        => $"length({column}) = {length} AND " + string.Join(" AND ", Enumerable.Range(1, length).Select(i => $"substr({column}, {i}, 1) BETWEEN '0' AND '9'"));

    public static string List(IEnumerable<string> values) => string.Join(", ", values.Select(v => $"'{v}'"));
}
