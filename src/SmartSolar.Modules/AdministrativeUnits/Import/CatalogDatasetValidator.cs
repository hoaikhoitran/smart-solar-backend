using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmartSolar.Modules.AdministrativeUnits.Import;

/// <summary>Outcome of validating a dataset (no database access). Rows are only meaningful when <see cref="IsValid"/>.</summary>
public sealed class CatalogValidationReport
{
    public CatalogManifest? Manifest { get; init; }
    public List<string> Errors { get; } = [];
    public List<CatalogCommuneRow> Communes { get; } = [];
    public List<CatalogReferencePointRow> ReferencePoints { get; } = [];

    /// <summary>File name → sha256 computed on the bytes read.</summary>
    public Dictionary<string, string> ComputedSha256 { get; } = new(StringComparer.Ordinal);

    public bool IsValid => Errors.Count == 0;

    /// <summary>Stable digest of the dataset content (source sha256 + every CSV checksum) used to refuse re-applying a key with other files.</summary>
    public string Fingerprint => string.Join(";", new[] { $"source={Manifest?.SourceSha256}" }
        .Concat(ComputedSha256.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}")));
}

/// <summary>
/// Validates a packaged dataset before anything touches the database: manifest fields, sha256 of every CSV against the manifest,
/// exact CSV headers, code formats as strings (province 2 digits, commune 5 digits — a code that lost its leading zero is rejected),
/// unit types, duplicates, province/commune consistency and every declared count. Errors carry the file and line. Current catalog only
/// (2026-12-14): a pre-2025 legacy conversion file is not part of a dataset.
/// </summary>
public static partial class CatalogDatasetValidator
{
    public static readonly string[] CommuneHeader = ["province_code", "commune_code", "name", "unit_type"];

    public static readonly string[] ReferencePointHeader = ["commune_code", "latitude", "longitude", "source"];

    /// <summary>Generous bounding box of Viet Nam including its islands (WGS 84 degrees); a point outside it is a data error.</summary>
    public const decimal MinLatitude = 6m, MaxLatitude = 24m, MinLongitude = 102m, MaxLongitude = 118m;

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{2,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex DatasetKeyFormat();

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Format();

    public static CatalogValidationReport Validate(CatalogDatasetFiles files)
    {
        CatalogManifest? manifest = null;
        string? parseError = null;
        try
        {
            manifest = CatalogManifestParser.Parse(files.ManifestJson);
        }
        catch (JsonException ex)
        {
            parseError = $"manifest.json is not valid JSON: {ex.Message}";
        }
        var report = new CatalogValidationReport { Manifest = manifest };
        if (manifest is null)
        {
            report.Errors.Add(parseError!);
            return report;
        }

        ValidateManifest(manifest, report);
        foreach (var (name, bytes) in files.Files) report.ComputedSha256[name] = CatalogDatasetFiles.Sha256(bytes);
        foreach (var name in new[] { CatalogDatasetFiles.CommunesFileName })
        {
            if (!files.Files.ContainsKey(name)) report.Errors.Add($"{name}: file is missing.");
            else if (!manifest.Files.TryGetValue(name, out var declared)) report.Errors.Add($"manifest.json: files.{name} (sha256) is missing.");
            else if (!string.Equals(declared, report.ComputedSha256[name], StringComparison.OrdinalIgnoreCase))
                report.Errors.Add($"{name}: sha256 {report.ComputedSha256[name]} does not match the manifest ({declared}).");
        }
        // The reference-point file is optional, but when it is present it is pinned by the manifest like the other files.
        if (files.Files.ContainsKey(CatalogDatasetFiles.ReferencePointsFileName))
        {
            const string name = CatalogDatasetFiles.ReferencePointsFileName;
            if (!manifest.Files.TryGetValue(name, out var declared)) report.Errors.Add($"manifest.json: files.{name} (sha256) is missing.");
            else if (!string.Equals(declared, report.ComputedSha256[name], StringComparison.OrdinalIgnoreCase))
                report.Errors.Add($"{name}: sha256 {report.ComputedSha256[name]} does not match the manifest ({declared}).");
        }
        foreach (var name in manifest.Files.Keys.Where(n => !files.Files.ContainsKey(n) && n is not CatalogDatasetFiles.CommunesFileName))
            report.Errors.Add(name == CatalogDatasetFiles.ReferencePointsFileName ? $"{name}: file is listed in the manifest but missing." : $"manifest.json: lists '{name}', which is not part of a catalog dataset.");

        if (files.Files.TryGetValue(CatalogDatasetFiles.CommunesFileName, out var communes)) ReadCommunes(communes, manifest, report);
        if (files.Files.TryGetValue(CatalogDatasetFiles.ReferencePointsFileName, out var points)) ReadReferencePoints(points, report);
        ValidateCounts(manifest.Counts, report);
        return report;
    }

    private static void ValidateManifest(CatalogManifest m, CatalogValidationReport report)
    {
        if (m.DatasetKey is null || !DatasetKeyFormat().IsMatch(m.DatasetKey))
            report.Errors.Add("manifest.json: datasetKey is missing or invalid (lower-case letters, digits and '-', 3–100 characters).");
        if (!AdministrativeCodeFormats.IsProvinceCode(m.ProvinceCode))
            report.Errors.Add($"manifest.json: provinceCode '{m.ProvinceCode}' must be a two-digit string (leading zeros kept).");
        if (string.IsNullOrWhiteSpace(m.ProvinceName)) report.Errors.Add("manifest.json: provinceName is missing.");
        if (m.ProvinceUnitType is null || !ProvinceUnitTypes.All.Contains(m.ProvinceUnitType))
            report.Errors.Add($"manifest.json: provinceUnitType '{m.ProvinceUnitType}' must be PROVINCE or MUNICIPALITY.");
        if (m.EffectiveFrom is null) report.Errors.Add("manifest.json: effectiveFrom is missing or not a yyyy-MM-dd date.");
        if (m.SourceUrl is null || !Uri.TryCreate(m.SourceUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            report.Errors.Add("manifest.json: source.url must be an absolute https URL.");
        if (m.SourceSha256 is null || !Sha256Format().IsMatch(m.SourceSha256))
            report.Errors.Add("manifest.json: source.sha256 must be 64 lower-case hexadecimal characters.");
    }

    private static List<IReadOnlyList<string>>? Rows(byte[] bytes, string file, string[] header, CatalogValidationReport report)
    {
        IReadOnlyList<IReadOnlyList<string>> rows;
        try
        {
            rows = CsvReader.Parse(bytes);
        }
        catch (Exception ex) when (ex is FormatException or System.Text.DecoderFallbackException)
        {
            report.Errors.Add($"{file}: not a valid UTF-8 CSV ({ex.Message}).");
            return null;
        }
        if (rows.Count == 0 || !rows[0].SequenceEqual(header))
        {
            report.Errors.Add($"{file}: header must be exactly '{string.Join(",", header)}'.");
            return null;
        }
        return rows.Skip(1).ToList();
    }

    private static void ReadCommunes(byte[] bytes, CatalogManifest manifest, CatalogValidationReport report)
    {
        const string file = CatalogDatasetFiles.CommunesFileName;
        var rows = Rows(bytes, file, CommuneHeader, report);
        if (rows is null) return;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < rows.Count; i++)
        {
            var line = i + 2;
            var r = rows[i];
            if (r.Count != CommuneHeader.Length)
            {
                report.Errors.Add($"{file}:{line}: expected {CommuneHeader.Length} columns, found {r.Count}.");
                continue;
            }
            var (province, code, name, type) = (r[0], r[1], r[2].Trim(), r[3]);
            var ok = true;
            if (!AdministrativeCodeFormats.IsProvinceCode(province) || province != manifest.ProvinceCode)
            {
                report.Errors.Add($"{file}:{line}: province_code '{province}' must be the manifest province '{manifest.ProvinceCode}'.");
                ok = false;
            }
            if (!AdministrativeCodeFormats.IsCommuneCode(code))
            {
                report.Errors.Add($"{file}:{line}: commune_code '{code}' must be exactly five digits (leading zeros kept).");
                ok = false;
            }
            if (name.Length is 0 or > 150)
            {
                report.Errors.Add($"{file}:{line}: name must be 1–150 characters.");
                ok = false;
            }
            if (!CommuneUnitTypes.All.Contains(type))
            {
                report.Errors.Add($"{file}:{line}: unit_type '{type}' must be WARD, COMMUNE or SPECIAL_ZONE.");
                ok = false;
            }
            if (ok && !seen.Add(code))
            {
                report.Errors.Add($"{file}:{line}: duplicate commune_code '{code}'.");
                ok = false;
            }
            if (ok) report.Communes.Add(new CatalogCommuneRow(line, province, code, name, type));
        }
    }

    private static void ReadReferencePoints(byte[] bytes, CatalogValidationReport report)
    {
        const string file = CatalogDatasetFiles.ReferencePointsFileName;
        var rows = Rows(bytes, file, ReferencePointHeader, report);
        if (rows is null) return;
        var communes = report.Communes.Select(c => c.Code).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < rows.Count; i++)
        {
            var line = i + 2;
            var r = rows[i];
            if (r.Count != ReferencePointHeader.Length)
            {
                report.Errors.Add($"{file}:{line}: expected {ReferencePointHeader.Length} columns, found {r.Count}.");
                continue;
            }
            var code = r[0];
            var source = r[3].Trim();
            var ok = true;
            if (!communes.Contains(code))
            {
                report.Errors.Add($"{file}:{line}: commune_code '{code}' is not a commune of communes.csv.");
                ok = false;
            }
            if (!TryCoordinate(r[1], MinLatitude, MaxLatitude, out var latitude))
            {
                report.Errors.Add($"{file}:{line}: latitude '{r[1]}' must be a decimal between {MinLatitude} and {MaxLatitude} with at most 6 decimals.");
                ok = false;
            }
            if (!TryCoordinate(r[2], MinLongitude, MaxLongitude, out var longitude))
            {
                report.Errors.Add($"{file}:{line}: longitude '{r[2]}' must be a decimal between {MinLongitude} and {MaxLongitude} with at most 6 decimals.");
                ok = false;
            }
            if (source.Length is 0 or > 300)
            {
                report.Errors.Add($"{file}:{line}: source is required (at most 300 characters): name the dataset or document the point comes from.");
                ok = false;
            }
            if (ok && !seen.Add(code))
            {
                report.Errors.Add($"{file}:{line}: duplicate reference point for commune '{code}' (ambiguous).");
                ok = false;
            }
            if (ok) report.ReferencePoints.Add(new CatalogReferencePointRow(line, code, latitude, longitude, source));
        }
    }

    private static bool TryCoordinate(string text, decimal min, decimal max, out decimal value)
        => decimal.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint,
               System.Globalization.CultureInfo.InvariantCulture, out value)
           && value >= min && value <= max && decimal.Round(value, 6) == value;

    private static void ValidateCounts(CatalogManifestCounts counts, CatalogValidationReport report)
    {
        if (!report.IsValid) return;   // counts are meaningless while rows were dropped
        void Check(string name, int? declared, int actual)
        {
            if (declared is null) report.Errors.Add($"manifest.json: counts.{name} is missing.");
            else if (declared != actual) report.Errors.Add($"counts.{name}: manifest declares {declared}, dataset has {actual}.");
        }
        Check("communes", counts.Communes, report.Communes.Count);
        Check("wards", counts.Wards, report.Communes.Count(c => c.UnitType == CommuneUnitTypes.Ward));
        Check("ruralCommunes", counts.RuralCommunes, report.Communes.Count(c => c.UnitType == CommuneUnitTypes.Commune));
        Check("specialZones", counts.SpecialZones, report.Communes.Count(c => c.UnitType == CommuneUnitTypes.SpecialZone));
    }
}
