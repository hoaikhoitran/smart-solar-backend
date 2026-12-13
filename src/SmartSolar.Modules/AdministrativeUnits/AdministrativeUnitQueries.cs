using SmartSolar.Modules.Common.Results;

namespace SmartSolar.Modules.AdministrativeUnits;

public sealed record ProvinceView(string Code, string Name, string UnitType);

/// <summary>
/// An official commune. <see cref="ReferencePoint"/> is its approximate administrative reference point (null when no
/// verified source was imported); it is not a rooftop location and must not replace a site's measured coordinates.
/// </summary>
public sealed record CommuneView(string Code, string Name, string UnitType, string ProvinceCode, CommuneReferencePointView? ReferencePoint = null);

/// <summary>WGS 84 degrees; <see cref="Kind"/> is always COMMUNE_REFERENCE_POINT.</summary>
public sealed record CommuneReferencePointView(decimal Latitude, decimal Longitude, string Source, string Kind = "COMMUNE_REFERENCE_POINT");

/// <summary>
/// Public (anonymous) reads of the official catalog: active provinces and active communes of a province (the current catalog only; the pre-2025
/// legacy lookup was removed on 2026-12-14). Read-only; cache-friendly.
/// </summary>
public sealed class AdministrativeUnitQueries(IAdministrativeCatalogReader reader, TimeProvider time)
{
    public const int MinQueryLength = 2;
    public const int MaxQueryLength = 100;

    public async Task<IReadOnlyList<ProvinceView>> ProvincesAsync(CancellationToken cancellationToken)
        => (await reader.ListActiveProvincesAsync(AdministrativeCatalogClock.Today(time), cancellationToken))
            .Select(p => new ProvinceView(p.Code, p.Name, p.UnitType)).ToList();

    public async Task<OperationResult<IReadOnlyList<CommuneView>>> CommunesAsync(string? provinceCode, string? q, string? unitType, CancellationToken cancellationToken)
    {
        var province = AdministrativeCodeFormats.Normalize(provinceCode);
        if (province is null || !AdministrativeCodeFormats.IsProvinceCode(province))
            return Invalid<IReadOnlyList<CommuneView>>("provinceCode", "'provinceCode' is required and must be a two-digit province code such as \"79\".");
        var type = AdministrativeCodeFormats.Normalize(unitType)?.ToUpperInvariant();
        if (type is not null && !CommuneUnitTypes.All.Contains(type))
            return Invalid<IReadOnlyList<CommuneView>>("unitType", "'unitType' must be WARD, COMMUNE or SPECIAL_ZONE.");
        if (q is { Length: > MaxQueryLength })
            return Invalid<IReadOnlyList<CommuneView>>("q", $"'q' must be at most {MaxQueryLength} characters.");
        var key = VietnameseText.Normalize(q);
        var today = AdministrativeCatalogClock.Today(time);
        var communes = await reader.ListActiveCommunesAsync(province, key.Length == 0 ? null : key, type, today, cancellationToken);
        return OperationResult<IReadOnlyList<CommuneView>>.Ok(communes.Select(c => new CommuneView(c.Code, c.Name, c.UnitType, c.ProvinceCode,
            c.ReferenceLatitude is { } lat && c.ReferenceLongitude is { } lon && c.ReferencePointSource is { } source
                ? new CommuneReferencePointView(lat, lon, source)
                : null)).ToList());
    }

    private static OperationResult<T> Invalid<T>(string field, string message)
        => OperationResult<T>.Fail(CommonErrorCodes.ValidationFailed, message, new Dictionary<string, string[]> { [field] = [message] });
}
