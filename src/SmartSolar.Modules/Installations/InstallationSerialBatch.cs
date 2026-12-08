using SmartSolar.Modules.Common.Results;

namespace SmartSolar.Modules.Installations;

/// <summary>
/// A continuous serial range typed as an input convenience (2026-12-08): <c>JK</c> + <c>000001</c>…<c>000100</c> stands for the 100 serial
/// numbers JK000001 … JK000100. The digits keep their width (leading zeros), both ends have the same width, and every generated serial is still
/// registered as its own asset. A range is never evidence that the devices exist: the technician only types it for devices actually installed.
/// </summary>
public sealed record SerialRangeInput(string? Prefix, string? Start, string? End, string? Suffix = null);

/// <summary>
/// Bulk registration of serialised devices of ONE product: an explicit list (non-continuous serials) or a continuous <see cref="Range"/>, never both.
/// Every serial becomes one asset row (quantity 1) through the standard registration, so the same validation, duplicate checks, atomicity and
/// idempotency apply; in addition the installed units may not exceed the authorized quantity of the product (contract, or the approved substitution).
/// </summary>
public sealed record SerialBatchInput(string AssetType, Guid? ProductId, string Manufacturer, string Model, IReadOnlyList<string>? SerialNumbers,
    SerialRangeInput? Range, string? PositionCode = null);

public static class SerialBatchRules
{
    /// <summary>Characters of a range prefix or suffix (letters, digits and common separators of manufacturer serials).</summary>
    public const int MaxAffixLength = 40;

    /// <summary>Digits of the numeric part of a range (18 fits a 64-bit integer).</summary>
    public const int MaxRangeDigits = 18;

    /// <summary>
    /// The serials of the batch, or the field errors. Serials are trimmed and upper-cased exactly as the standard registration stores them; a
    /// serial longer than 100 characters, a duplicate, an empty entry or more than <see cref="InstallationLimits.MaxAssetsPerRequest"/> serials are refused.
    /// </summary>
    public static (IReadOnlyList<string>? Serials, Dictionary<string, string[]> Errors) Expand(SerialBatchInput input)
    {
        var errors = new Dictionary<string, string[]>();
        var hasList = input.SerialNumbers is { Count: > 0 };
        var hasRange = input.Range is not null;
        if (hasList == hasRange)
        {
            errors["serialNumbers"] = ["Give either serialNumbers (an explicit list) or range (a continuous range), not both."];
            return (null, errors);
        }

        List<string> serials;
        if (hasList)
        {
            if (input.SerialNumbers!.Count > InstallationLimits.MaxAssetsPerRequest)
            {
                errors["serialNumbers"] = [$"Register at most {InstallationLimits.MaxAssetsPerRequest} serial numbers at a time."];
                return (null, errors);
            }
            serials = [];
            for (var i = 0; i < input.SerialNumbers.Count; i++)
            {
                var serial = input.SerialNumbers[i]?.Trim();
                if (string.IsNullOrEmpty(serial)) errors[$"serialNumbers[{i}]"] = ["A serial number cannot be empty."];
                else serials.Add(serial.ToUpperInvariant());
            }
            if (errors.Count > 0) return (null, errors);
        }
        else
        {
            var range = Range(input.Range!, errors);
            if (range is null) return (null, errors);
            serials = range;
        }

        if (serials.FirstOrDefault(s => s.Length > 100) is { } tooLong)
        {
            errors["serialNumbers"] = [$"Serial number {tooLong[..Math.Min(tooLong.Length, 20)]}… is longer than 100 characters."];
            return (null, errors);
        }
        var duplicates = serials.GroupBy(s => s, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).Take(10).ToList();
        if (duplicates.Count > 0)
        {
            errors["serialNumbers"] = [$"The same serial number appears more than once: {string.Join(", ", duplicates)}."];
            return (null, errors);
        }
        return (serials, errors);
    }

    private static List<string>? Range(SerialRangeInput range, Dictionary<string, string[]> errors)
    {
        var prefix = range.Prefix?.Trim() ?? "";
        var suffix = range.Suffix?.Trim() ?? "";
        var start = range.Start?.Trim() ?? "";
        var end = range.End?.Trim() ?? "";
        if (prefix.Length > MaxAffixLength || !prefix.All(AffixChar)) errors["range.prefix"] = [$"Up to {MaxAffixLength} letters, digits, '-', '_', '/' or '.'."];
        if (suffix.Length > MaxAffixLength || !suffix.All(AffixChar)) errors["range.suffix"] = [$"Up to {MaxAffixLength} letters, digits, '-', '_', '/' or '.'."];
        if (!Digits(start)) errors["range.start"] = [$"The start is the numeric part of the first serial: 1 to {MaxRangeDigits} digits (keep its leading zeros)."];
        if (!Digits(end)) errors["range.end"] = [$"The end is the numeric part of the last serial: 1 to {MaxRangeDigits} digits (keep its leading zeros)."];
        if (errors.Count > 0) return null;
        if (start.Length != end.Length)
        {
            errors["range.end"] = ["The start and the end must have the same number of digits (e.g. 000001 and 000100)."];
            return null;
        }
        var first = long.Parse(start, System.Globalization.CultureInfo.InvariantCulture);
        var last = long.Parse(end, System.Globalization.CultureInfo.InvariantCulture);
        if (last < first)
        {
            errors["range.end"] = ["The end must not be lower than the start."];
            return null;
        }
        if (last - first + 1 > InstallationLimits.MaxAssetsPerRequest)
        {
            errors["range"] = [$"A range generates at most {InstallationLimits.MaxAssetsPerRequest} serial numbers; register longer runs in several batches."];
            return null;
        }
        var width = start.Length;
        var serials = new List<string>((int)(last - first + 1));
        for (var n = first; n <= last; n++)
            serials.Add($"{prefix}{n.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width, '0')}{suffix}".ToUpperInvariant());
        return serials;
    }

    private static bool Digits(string value) => value.Length is >= 1 and <= MaxRangeDigits && value.All(char.IsAsciiDigit);

    private static bool AffixChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '/' or '.';
}

public sealed partial class InstallationHandlers
{
    /// <summary>
    /// Registers a batch of serialised devices of one product (explicit list or continuous range) in one transaction through
    /// <see cref="RegisterAssetsAsync"/>: all or nothing, same idempotency key semantics and the same authorized-quantity rule as every registration.
    /// </summary>
    public async Task<OperationResult<InstallationTechnicianView>> RegisterSerialBatchAsync(Guid technicianUserId, Guid projectId, SerialBatchInput input,
        CancellationToken cancellationToken, string? idempotencyKey = null)
    {
        var (serials, errors) = SerialBatchRules.Expand(input);
        if (serials is null)
            return OperationResult<InstallationTechnicianView>.Fail(InstallationErrorCodes.SerialRangeInvalid, "The serial numbers of the batch are invalid.", errors);
        var assets = serials.Select(s => new AssetInput(input.AssetType, input.ProductId, input.Manufacturer, input.Model, s, input.PositionCode, null)).ToList();
        return await RegisterAssetsAsync(technicianUserId, projectId, assets, cancellationToken, idempotencyKey);
    }

    /// <summary>
    /// Authorized installation quantity (owner rule 2026-12-08), the same for every registration method, the substitution approval and the completion
    /// report: per contracted equipment type (PANEL, INVERTER) the installation's own registered units (lots count their quantity; after-sales replacements
    /// excluded, as in the contract comparison) never exceed the contracted units of that type. Equipment of another product stays a pending difference
    /// until a Manager approves the substitution (existing workflow); a substitution never raises the authorized total. A contract without catalog panels /
    /// inverters (legacy, not comparable) has no limit here. <paramref name="added"/> are units about to be registered (none for a re-check).
    /// </summary>
    private async Task<OperationResult<bool>?> AuthorizedQuantityProblemAsync(InstallationProject project, IReadOnlyList<AssetInput> added, CancellationToken token)
    {
        var contracted = await unitOfWork.GetContractedEquipmentAsync(project.ContractId, token);
        if (contracted.Count == 0) return null;
        var authorized = contracted.GroupBy(c => TypeOf(c.ProductType)).Where(g => g.Key is not null)
            .ToDictionary(g => g.Key!, g => (int)Math.Floor(g.Sum(c => c.Quantity)));
        var installed = (await unitOfWork.GetAssetsAsync(project.Id, token)).Where(a => a.ServiceRequestId is null)
            .GroupBy(a => a.AssetType).ToDictionary(g => g.Key, g => g.Sum(a => a.Quantity));
        var requested = added.GroupBy(a => a.AssetType.Trim().ToUpperInvariant()).ToDictionary(g => g.Key, g => g.Sum(a => a.Units));
        var problems = new Dictionary<string, string[]>();
        foreach (var (type, limit) in authorized)
        {
            var already = installed.GetValueOrDefault(type);
            var more = requested.GetValueOrDefault(type);
            if (already + more > limit && (more > 0 || added.Count == 0))
                problems[$"type:{type}"] = [$"Authorized {limit}, already registered {already}, requested {more}."];
        }
        return problems.Count == 0 ? null : OperationResult<bool>.Fail(InstallationErrorCodes.AssetQuantityExceeded,
            "The installation would exceed the authorized equipment quantity of the contract. Correct or remove registrations first; a different product "
            + "replaces contracted units through the Manager's substitution approval, never in addition to them.", problems);
    }

    /// <summary>
    /// The authorized-quantity rule for a correction of <paramref name="asset"/> into <paramref name="newUnits"/> units of <paramref name="newType"/>: refused only
    /// when it raises a contracted type's total above its authorized units. A correction that lowers or keeps an existing (legacy) over-count is allowed,
    /// so inconsistent historical data can always be repaired.
    /// </summary>
    private async Task<OperationResult<bool>?> CorrectionQuantityProblemAsync(InstallationProject project, InstalledAsset asset, string newType, int newUnits,
        CancellationToken token)
    {
        if (asset.ServiceRequestId is not null) return null;
        var contracted = await unitOfWork.GetContractedEquipmentAsync(project.ContractId, token);
        if (contracted.Count == 0) return null;
        var authorized = contracted.GroupBy(c => TypeOf(c.ProductType)).Where(g => g.Key is not null)
            .ToDictionary(g => g.Key!, g => (int)Math.Floor(g.Sum(c => c.Quantity)));
        // The stored (pre-correction) totals of the installation's own registrations.
        var assets = await unitOfWork.GetAssetsAsync(project.Id, token);
        var before = assets.Where(a => a.ServiceRequestId is null).GroupBy(a => a.AssetType).ToDictionary(g => g.Key, g => g.Sum(a => a.Quantity));
        var stored = assets.Single(a => a.Id == asset.Id);
        var after = new Dictionary<string, int>(before);
        after[stored.AssetType] = after.GetValueOrDefault(stored.AssetType) - stored.Quantity;
        after[newType] = after.GetValueOrDefault(newType) + newUnits;
        var problems = new Dictionary<string, string[]>();
        foreach (var (type, limit) in authorized)
        {
            var was = before.GetValueOrDefault(type);
            var will = after.GetValueOrDefault(type);
            if (will > limit && will > was) problems[$"type:{type}"] = [$"Authorized {limit}, registered {was}, after the correction {will}."];
        }
        return problems.Count == 0 ? null : OperationResult<bool>.Fail(InstallationErrorCodes.AssetQuantityExceeded,
            "The correction would raise the equipment above the authorized quantity of the contract.", problems);
    }

    private static string? TypeOf(string productType) => Catalog.Constants.ProductTypes.Normalize(productType) switch
    {
        var t when t == Catalog.Constants.ProductTypes.SolarPanel => AssetTypes.Panel,
        var t when t == Catalog.Constants.ProductTypes.Inverter => AssetTypes.Inverter,
        _ => null,
    };
}
