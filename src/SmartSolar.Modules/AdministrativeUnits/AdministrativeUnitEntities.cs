namespace SmartSolar.Modules.AdministrativeUnits;

/// <summary>
/// An official province-level unit (Quyết định 19/2025/QĐ-TTg codes: two digits, leading zeros kept, e.g. "01", "79").
/// Reference data loaded only by the controlled catalog import (CLI); never edited through the API.
/// <see cref="ValidTo"/> = null while the code is in force.
/// </summary>
public sealed class AdministrativeProvince
{
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string UnitType { get; set; } = null!;
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public string DatasetKey { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// An official commune-level unit after the 2025 reorganisation (phường / xã / đặc khu): five-digit code, leading zeros kept.
/// There is no district level any more. A code that disappears from a newer dataset is closed (<see cref="ValidTo"/>), never deleted.
/// </summary>
public sealed class AdministrativeCommune
{
    public string Code { get; set; } = null!;
    public string ProvinceCode { get; set; } = null!;
    public string Name { get; set; } = null!;

    /// <summary>Accent-free, lower-case form of <see cref="Name"/> (see <see cref="VietnameseText.Normalize"/>) for search.</summary>
    public string SearchName { get; set; } = null!;

    public string UnitType { get; set; } = null!;
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public string DatasetKey { get; set; } = null!;

    /// <summary>
    /// Optional reference point of the commune (WGS 84 degrees) with its source. It is an APPROXIMATE administrative point
    /// (for example a centroid or the commune office), never a rooftop location: a site keeps its own measured coordinates.
    /// All three are null until a verified source is imported (commune-reference-points.csv).
    /// </summary>
    public decimal? ReferenceLatitude { get; set; }
    public decimal? ReferenceLongitude { get; set; }
    public string? ReferencePointSource { get; set; }
}

// 2026-12-14: administrative_legacy_commune_map (pre-2025 conversion table) and administrative_catalog_import (import history) were removed —
// SmartSolar uses the current catalog only; the importer stays idempotent through the data diff.

public static class ProvinceUnitTypes
{
    public const string Province = "PROVINCE";
    public const string Municipality = "MUNICIPALITY";
    public static readonly IReadOnlyList<string> All = [Province, Municipality];
}

public static class CommuneUnitTypes
{
    public const string Ward = "WARD";
    public const string Commune = "COMMUNE";
    public const string SpecialZone = "SPECIAL_ZONE";
    public static readonly IReadOnlyList<string> All = [Ward, Commune, SpecialZone];
}

public static class AdministrativeUnitErrorCodes
{
    /// <summary>The province or commune code is not in the catalog, or the commune is not inside the province.</summary>
    public const string LocationUnknown = "ADMINISTRATIVE_LOCATION_UNKNOWN";

    /// <summary>The code exists but is no longer in force (closed by a newer dataset): refused for new values.</summary>
    public const string LocationSuperseded = "ADMINISTRATIVE_LOCATION_SUPERSEDED";

    /// <summary>A well-formed province outside SmartSolar's service area (Ho Chi Minh City, province 79): out of scope, not dispatchable.</summary>
    public const string LocationOutOfServiceArea = "ADMINISTRATIVE_LOCATION_OUT_OF_SERVICE_AREA";
}

/// <summary>Code formats of the official catalog (strings: leading zeros are significant).</summary>
public static class AdministrativeCodeFormats
{
    public const int ProvinceCodeLength = 2;
    public const int CommuneCodeLength = 5;

    public static bool IsProvinceCode(string? code) => IsDigits(code, ProvinceCodeLength);

    public static bool IsCommuneCode(string? code) => IsDigits(code, CommuneCodeLength);

    public static string? Normalize(string? code) => string.IsNullOrWhiteSpace(code) ? null : code.Trim();

    private static bool IsDigits(string? code, int length) => code is not null && code.Length == length && code.All(char.IsAsciiDigit);
}
