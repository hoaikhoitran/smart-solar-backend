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
/// idempotency apply; the product must be a contracted product and the installed units may not exceed its contracted quantity (signed contract).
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
    /// The signed equipment agreement (owner decision 2026-12-14): after both parties signed, the installed equipment is exactly the contract's — no
    /// substitution, no alternative product, no override by any role. Per contracted catalog product of a tracked type (PANEL, INVERTER, BATTERY, METER),
    /// the installation's own registered units (lots count their quantity; after-sales replacements excluded) never exceed the contracted quantity, and a
    /// tracked device of a product the contract does not list is refused. Different physical units (other serials) of the contracted product are fine.
    /// A contract whose quotation lists no catalog equipment (legacy / custom lines) has nothing to validate against. <paramref name="added"/> are the
    /// units about to be registered (none for a re-check).
    /// </summary>
    private async Task<OperationResult<bool>?> AuthorizedQuantityProblemAsync(InstallationProject project, IReadOnlyList<AssetInput> added, CancellationToken token)
    {
        var contracted = await unitOfWork.GetContractedEquipmentAsync(project.ContractId, token);
        if (contracted.Count == 0) return null;
        var lines = Signed(contracted);
        var notContracted = new Dictionary<string, string[]>();
        for (var i = 0; i < added.Count; i++)
            if (NotContractedProblem(added[i].AssetType.Trim().ToUpperInvariant(), added[i].ProductId, lines) is { } why) notContracted[$"assets[{i}].productId"] = [why];
        if (notContracted.Count > 0)
            return OperationResult<bool>.Fail(InstallationErrorCodes.EquipmentNotContracted,
                "Only the contracted equipment can be installed: the signed contract fixes the products and quantities (no substitution).", notContracted);
        var installed = (await unitOfWork.GetAssetsAsync(project.Id, token)).Where(a => a.ServiceRequestId is null && a.ProductId is not null)
            .GroupBy(a => a.ProductId!.Value).ToDictionary(g => g.Key, g => g.Sum(a => a.Quantity));
        var requested = added.Where(a => a.ProductId is not null).GroupBy(a => a.ProductId!.Value).ToDictionary(g => g.Key, g => g.Sum(a => a.Units));
        var problems = new Dictionary<string, string[]>();
        foreach (var (productId, line) in lines)
        {
            var already = installed.GetValueOrDefault(productId);
            var more = requested.GetValueOrDefault(productId);
            if (already + more > line.Units && (more > 0 || added.Count == 0))
                problems[$"product:{productId}"] = [$"{line.Name}: contracted {line.Units}, already registered {already}, requested {more}."];
        }
        return problems.Count == 0 ? null : OperationResult<bool>.Fail(InstallationErrorCodes.AssetQuantityExceeded,
            "The installation would exceed the contracted quantity of a product. Correct or remove registrations first.", problems);
    }

    /// <summary>
    /// The signed-equipment rule for a correction of <paramref name="asset"/> into <paramref name="newUnits"/> units of <paramref name="newProductId"/>
    /// (<paramref name="newType"/>): a tracked device must stay a contracted product of its type, and a contracted product's total may not rise above its
    /// contracted quantity. A correction that lowers or keeps an existing (historical) over-count, or moves a device back to a contracted product, is
    /// allowed, so inconsistent historical data can always be repaired.
    /// </summary>
    private async Task<OperationResult<bool>?> CorrectionQuantityProblemAsync(InstallationProject project, InstalledAsset asset, string newType, Guid? newProductId,
        int newUnits, CancellationToken token)
    {
        if (asset.ServiceRequestId is not null) return null;
        var contracted = await unitOfWork.GetContractedEquipmentAsync(project.ContractId, token);
        if (contracted.Count == 0) return null;
        var lines = Signed(contracted);
        if (NotContractedProblem(newType, newProductId, lines) is { } why)
            return OperationResult<bool>.Fail(InstallationErrorCodes.EquipmentNotContracted,
                "Only the contracted equipment can be installed: the signed contract fixes the products and quantities (no substitution).",
                new Dictionary<string, string[]> { ["productId"] = [why] });
        var assets = (await unitOfWork.GetAssetsAsync(project.Id, token)).Where(a => a.ServiceRequestId is null).ToList();
        var before = assets.Where(a => a.ProductId is not null).GroupBy(a => a.ProductId!.Value).ToDictionary(g => g.Key, g => g.Sum(a => a.Quantity));
        var stored = assets.Single(a => a.Id == asset.Id);
        var after = new Dictionary<Guid, int>(before);
        if (stored.ProductId is { } oldProduct) after[oldProduct] = after.GetValueOrDefault(oldProduct) - stored.Quantity;
        if (newProductId is { } product) after[product] = after.GetValueOrDefault(product) + newUnits;
        var problems = new Dictionary<string, string[]>();
        foreach (var (productId, line) in lines)
        {
            var was = before.GetValueOrDefault(productId);
            var will = after.GetValueOrDefault(productId);
            if (will > line.Units && will > was) problems[$"product:{productId}"] = [$"{line.Name}: contracted {line.Units}, registered {was}, after the correction {will}."];
        }
        return problems.Count == 0 ? null : OperationResult<bool>.Fail(InstallationErrorCodes.AssetQuantityExceeded,
            "The correction would raise a product above its contracted quantity.", problems);
    }

    /// <summary>
    /// Differences between the installation's own tracked equipment and the signed contract (every tracked type): a contracted product installed in another
    /// quantity, or a product the contract does not list. Owner decision 2026-12-14 (Option B): no exception — a substitution approved before
    /// post-signing substitution was removed is audit history only and never authorizes a difference.
    /// </summary>
    private async Task<IReadOnlyList<EquipmentDifference>> SignedEquipmentDifferencesAsync(InstallationProject p, CancellationToken token)
    {
        var contracted = await unitOfWork.GetContractedEquipmentAsync(p.ContractId, token);
        if (contracted.Count == 0) return [];
        var installed = (await unitOfWork.GetAssetsAsync(p.Id, token)).Where(a => a.ServiceRequestId is null && IsTracked(a.AssetType))
            .GroupBy(a => (a.ProductId, a.AssetType)).ToList();
        var differences = new List<EquipmentDifference>();
        foreach (var c in contracted)
        {
            var count = installed.Where(g => g.Key.ProductId == c.ProductId).Sum(g => g.Sum(a => a.Quantity));
            if (count != c.Quantity) differences.Add(new(c.ProductId, c.ProductType, c.Name, c.Quantity, count));
        }
        foreach (var g in installed.Where(g => g.Key.ProductId is not { } id || contracted.All(c => c.ProductId != id)))
            differences.Add(new(g.Key.ProductId ?? Guid.Empty, g.Key.AssetType, g.First().Model, 0, g.Sum(a => a.Quantity)));
        return differences;
    }

    /// <summary>The contract's catalog equipment per product (whole units).</summary>
    private static Dictionary<Guid, (string? Type, int Units, string Name)> Signed(IReadOnlyList<ContractedEquipment> contracted)
        => contracted.ToDictionary(c => c.ProductId, c => (TypeOf(c.ProductType), (int)Math.Floor(c.Quantity), c.Name));

    /// <summary>A tracked device whose product is not a contracted product of the same equipment type (null: allowed).</summary>
    private static string? NotContractedProblem(string assetType, Guid? productId, Dictionary<Guid, (string? Type, int Units, string Name)> lines)
    {
        if (!IsTracked(assetType)) return null;
        if (productId is { } id && lines.TryGetValue(id, out var line) && line.Type == assetType) return null;
        return lines.Values.Any(l => l.Type == assetType)
            ? $"This {assetType} is not a contracted product: install one of the contract's {assetType} products ({string.Join(", ", lines.Values.Where(l => l.Type == assetType).Select(l => l.Name))})."
            : $"The contract lists no {assetType}: none can be installed.";
    }

    /// <summary>Equipment types the signed contract fixes (catalog-tracked devices).</summary>
    private static bool IsTracked(string assetType) => assetType is AssetTypes.Panel or AssetTypes.Inverter or "BATTERY" or "METER";

    private static string? TypeOf(string productType) => Catalog.Constants.ProductTypes.Normalize(productType) switch
    {
        var t when t == Catalog.Constants.ProductTypes.SolarPanel => AssetTypes.Panel,
        var t when t == Catalog.Constants.ProductTypes.Inverter => AssetTypes.Inverter,
        var t when t == Catalog.Constants.ProductTypes.Battery => "BATTERY",
        var t when t == Catalog.Constants.ProductTypes.Meter => "METER",
        _ => null,
    };
}
