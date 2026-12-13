using System.Globalization;
using System.Text;
using SmartSolar.Modules.Common.Results;
using ProductTypes = SmartSolar.Modules.Catalog.Constants.ProductTypes;
using ProductTrackingKinds = SmartSolar.Modules.Catalog.Constants.ProductTrackingKinds;

namespace SmartSolar.Modules.Installations;

/// <summary>
/// One contracted physical product of the signed quotation version next to what was actually installed or used. EQUIPMENT (panels, inverters, batteries,
/// meters) is counted from the installation assets (whole units; after-sales replacements excluded); MATERIAL (every other physical product type) from the
/// material consumption record. Contracted quantities are the quotation's immutable decimals.
/// </summary>
/// <param name="LineNumbers">The quotation lines of this product (normally one).</param>
/// <param name="AssetType">The asset type a registration of this product uses (PANEL, INVERTER, BATTERY, METER or OTHER).</param>
/// <param name="InstalledQuantity">Units of installation assets naming this product (0 for a material that is recorded as consumption).</param>
/// <param name="RemainingQuantity">EQUIPMENT: max(0, contracted − installed). MATERIAL: max(0, contracted − actual), or the contracted quantity while unrecorded.</param>
/// <param name="ExcessQuantity">EQUIPMENT: max(0, installed − contracted). MATERIAL: max(0, actual − contracted), 0 while unrecorded.</param>
/// <param name="WarrantyMonths">The catalog warranty a new registration copies; null when the catalog has none or the product was deleted.</param>
/// <param name="InCatalog">False when the product was deleted from the catalog since: the line stays visible, new registrations cannot name it.</param>
/// <param name="Registrable">A new asset registration can confirm this product (see <paramref name="RegistrationLimitation"/> otherwise).</param>
/// <param name="RegistrationLimitation">PRODUCT_NOT_IN_CATALOG, FRACTIONAL_QUANTITY (assets count whole units) or RECORDED_AS_MATERIAL; null when registrable.</param>
/// <param name="ApprovalRelevant">Name kept for compatibility (no approval exists since 2026-12-14): true for tracked equipment (panel, inverter, battery, meter),
/// whose installed quantity must equal the contracted quantity before the completion report; other products never block it.</param>
/// <param name="TrackingKind">EQUIPMENT (installed assets) or MATERIAL (actual consumption).</param>
/// <param name="ActualQuantity">EQUIPMENT: the installed units. MATERIAL: the recorded consumption, 0 when recorded as not used, null while not recorded.</param>
/// <param name="QuantityDifference">Actual − contracted (e.g. +5 or −4.5); null while a material is not recorded. Informational: no approval, no price change.</param>
/// <param name="MaterialUsageId">The material record to correct or remove; null for equipment and unrecorded materials.</param>
public sealed record ContractedEquipmentItemView(IReadOnlyList<int> LineNumbers, Guid ProductId, string? Sku, string Name, string? Brand, string? Model,
    string ProductType, string AssetType, string Unit, decimal ContractedQuantity, int InstalledQuantity, decimal RemainingQuantity, decimal ExcessQuantity,
    int? WarrantyMonths, bool InCatalog, bool Registrable, string? RegistrationLimitation, bool ApprovalRelevant, string TrackingKind = ProductTrackingKinds.Equipment,
    decimal? ActualQuantity = null, decimal? QuantityDifference = null, Guid? MaterialUsageId = null, DateTimeOffset? ActualRecordedAt = null);

/// <summary>
/// Installation assets whose product is not on the signed quotation, grouped by product and type: since 2026-12-14 a tracked device can no longer be
/// registered this way (only historical registrations, or OTHER material rows, appear here); a tracked one blocks the completion until corrected.
/// </summary>
public sealed record UncontractedAssetView(Guid? ProductId, string AssetType, string Manufacturer, string Model, int InstalledQuantity, IReadOnlyList<Guid> AssetIds);

/// <summary>A recorded consumption of a material that is not on the signed quotation (an additional material).</summary>
public sealed record UncontractedMaterialView(Guid MaterialUsageId, Guid ProductId, string? Sku, string Name, string ProductType, string Unit, decimal ActualQuantity,
    DateTimeOffset RecordedAt, DateTimeOffset UpdatedAt);

/// <summary>A quotation line that is not installed equipment: SERVICE (labor, transport, other service) or NO_CATALOG_PRODUCT (a free-text line).</summary>
public sealed record ExcludedQuotationLineView(int LineNumber, string Name, string Unit, decimal Quantity, string Reason);

/// <summary>
/// The contracted equipment and materials of the project (from the quotation version the contract was signed on) against the registered installation
/// assets and the recorded material consumption. Read-only: loading it never creates an asset or a material record. <see cref="Comparison"/> is the
/// panel/inverter comparison that gates the completion report (materials never do).
/// </summary>
/// <param name="CanModifyAssets">The caller may register, correct and remove assets and material records now; otherwise <paramref name="ModifyBlockedReason"/> is
/// the error code a mutation would return (INSTALLATION_ASSIGNMENT_NOT_ACCEPTED, INSTALLATION_INVALID_STATE, INSTALLATION_REWORK_SCHEDULE_REQUIRED, FORBIDDEN for staff).</param>
public sealed record ContractedEquipmentView(Guid ProjectId, Guid ContractId, string ContractNumber, Guid QuotationId, int QuotationVersion, string QuoteNumber,
    string ProjectStatus, int Revision, bool CanModifyAssets, string? ModifyBlockedReason, IReadOnlyList<ContractedEquipmentItemView> Items,
    IReadOnlyList<UncontractedAssetView> Uncontracted, IReadOnlyList<ExcludedQuotationLineView> ExcludedLines, EquipmentComparisonView Comparison,
    IReadOnlyList<UncontractedMaterialView>? UncontractedMaterials = null);

public static class ContractedEquipmentLimitations
{
    public const string ProductNotInCatalog = "PRODUCT_NOT_IN_CATALOG";
    public const string FractionalQuantity = "FRACTIONAL_QUANTITY";
    /// <summary>A physical material: its actual consumption is recorded through the material endpoints, not as an installed asset.</summary>
    public const string RecordedAsMaterial = "RECORDED_AS_MATERIAL";
}

public static class ExcludedLineReasons
{
    public const string Service = "SERVICE";
    public const string NoCatalogProduct = "NO_CATALOG_PRODUCT";
}

/// <summary>Correction of one installation asset: the full new values (as for registration), the project revision read by the client and why.</summary>
public sealed record AssetCorrectionInput(int? ExpectedRevision, AssetInput Asset, string? Reason);

public sealed partial class InstallationHandlers
{
    /// <summary>
    /// The contracted equipment and materials of a project the technician can see (current or completed assignment; 404 otherwise), compared with the
    /// installation assets and the material consumption. Fully matched products stay listed. Nothing is written.
    /// </summary>
    public async Task<OperationResult<ContractedEquipmentView>> GetContractedEquipmentForTechnicianAsync(Guid technicianUserId, Guid projectId,
        CancellationToken cancellationToken)
    {
        if (await VisibleAssignmentAsync(technicianUserId, projectId, cancellationToken) is not { } assignment) return NotFound<ContractedEquipmentView>();
        var p = await unitOfWork.FindProjectAsync(projectId, false, cancellationToken);
        return p is null ? NotFound<ContractedEquipmentView>() : await ContractedEquipmentViewAsync(p, ModifyBlockedReason(p, assignment), cancellationToken);
    }

    /// <summary>Manager/Admin: the same comparison, read-only (staff never record assets or materials through the installation).</summary>
    public async Task<OperationResult<ContractedEquipmentView>> GetContractedEquipmentForManagerAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var p = await unitOfWork.FindProjectAsync(projectId, false, cancellationToken);
        return p is null ? NotFound<ContractedEquipmentView>() : await ContractedEquipmentViewAsync(p, CommonErrorCodes.Forbidden, cancellationToken);
    }

    private async Task<OperationResult<ContractedEquipmentView>> ContractedEquipmentViewAsync(InstallationProject p, string? blocked, CancellationToken cancellationToken)
    {
        if (await unitOfWork.GetContractedEquipmentSourceAsync(p.ContractId, cancellationToken) is not { } source)
            return OperationResult<ContractedEquipmentView>.Fail(InstallationErrorCodes.ContractNotFound, "The project's contract was not found.");

        // Units registered by the installation itself (not by an after-sales replacement), like the panel/inverter comparison.
        var installed = (await unitOfWork.GetAssetsAsync(p.Id, cancellationToken)).Where(a => a.ServiceRequestId is null).ToList();
        var usages = (await unitOfWork.GetMaterialUsagesAsync(p.Id, cancellationToken)).ToDictionary(u => u.ProductId);
        var items = new List<ContractedEquipmentItemView>();
        var excluded = new List<ExcludedQuotationLineView>();
        foreach (var line in source.Lines.Where(l => l.ProductId is null || l.ProductType is null))
            excluded.Add(new(line.LineNumber, line.Name, line.Unit, line.Quantity, ExcludedLineReasons.NoCatalogProduct));
        foreach (var line in source.Lines.Where(l => l.ProductId is not null && l.ProductType is not null && ProductTypes.IsService(l.ProductType)))
            excluded.Add(new(line.LineNumber, line.Name, line.Unit, line.Quantity, ExcludedLineReasons.Service));
        foreach (var group in source.Lines.Where(l => l.ProductId is not null && l.ProductType is not null && !ProductTypes.IsService(l.ProductType))
                     .GroupBy(l => l.ProductId!.Value))
        {
            var first = group.OrderBy(l => l.LineNumber).First();
            var productType = ProductTypes.Normalize(first.ProductType!);
            var kind = ProductTypes.TrackingKindOf(productType);
            var contracted = group.Sum(l => l.Quantity);
            var units = installed.Where(a => a.ProductId == group.Key).Sum(a => a.Quantity);
            usages.TryGetValue(group.Key, out var usage);
            decimal? actual = kind == ProductTrackingKinds.Equipment ? units : usage?.Quantity;
            var limitation = kind == ProductTrackingKinds.Material ? ContractedEquipmentLimitations.RecordedAsMaterial
                : !first.InCatalog ? ContractedEquipmentLimitations.ProductNotInCatalog
                : contracted != decimal.Truncate(contracted) ? ContractedEquipmentLimitations.FractionalQuantity
                : null;
            items.Add(new ContractedEquipmentItemView(group.Select(l => l.LineNumber).Order().ToList(), group.Key, first.Sku, first.Name, first.Brand, first.Model,
                productType, AssetTypeFor(productType), first.Unit, contracted, units,
                actual is { } a1 ? Math.Max(0m, contracted - a1) : contracted, actual is { } a2 ? Math.Max(0m, a2 - contracted) : 0m,
                first.CatalogWarrantyMonths, first.InCatalog, limitation is null, limitation,
                productType is ProductTypes.SolarPanel or ProductTypes.Inverter or ProductTypes.Battery or ProductTypes.Meter,
                kind, actual, actual - contracted, usage?.Id, Local(usage?.UpdatedAt)));
        }
        var contractedIds = items.Select(i => i.ProductId).ToHashSet();
        var uncontracted = installed.Where(a => a.ProductId is not { } id || !contractedIds.Contains(id))
            .GroupBy(a => (a.ProductId, a.AssetType, Manufacturer: a.ProductId is null ? a.Manufacturer : "", Model: a.ProductId is null ? a.Model : ""))
            .Select(g => new UncontractedAssetView(g.Key.ProductId, g.Key.AssetType, g.First().Manufacturer, g.First().Model, g.Sum(a => a.Quantity),
                g.Select(a => a.Id).ToList()))
            .OrderBy(u => u.AssetType, StringComparer.Ordinal).ThenBy(u => u.Model, StringComparer.Ordinal).ToList();
        var extraUsages = usages.Values.Where(u => !contractedIds.Contains(u.ProductId)).ToList();
        var products = await unitOfWork.GetProductSummariesAsync(extraUsages.Select(u => u.ProductId).ToList(), cancellationToken);
        var uncontractedMaterials = extraUsages
            .Select(u => products.TryGetValue(u.ProductId, out var product)
                ? new UncontractedMaterialView(u.Id, u.ProductId, product.Sku, product.Name, ProductTypes.Normalize(product.ProductType), u.Unit, u.Quantity,
                    Local(u.RecordedAt)!.Value, Local(u.UpdatedAt)!.Value)
                : new UncontractedMaterialView(u.Id, u.ProductId, null, "", "", u.Unit, u.Quantity, Local(u.RecordedAt)!.Value, Local(u.UpdatedAt)!.Value))
            .OrderBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => m.MaterialUsageId).ToList();

        return OperationResult<ContractedEquipmentView>.Ok(new ContractedEquipmentView(p.Id, source.ContractId, source.ContractNumber, source.QuotationId,
            source.QuotationVersion, source.QuoteNumber, p.Status, p.Revision, blocked is null, blocked, items, uncontracted,
            excluded.OrderBy(e => e.LineNumber).ToList(), LocalSteps(await EquipmentComparisonAsync(p, cancellationToken)), uncontractedMaterials));
    }

    /// <summary>
    /// Corrects one installation asset registered by mistake (wrong product, type, count, serial, manufacturer, model or position) while the project is
    /// IN_PROGRESS or REWORK_REQUIRED, by its accepted responsible technician, against the project revision the client read. The same validation as a
    /// registration applies; the warranty stays the catalog's (copied again only when the product changes). One transaction: the asset, the panel/inverter
    /// comparison (an active substitution approval is superseded only when the compared sets change), the ASSET_CORRECTED audit (old → new) and the
    /// project revision. Contracted quantities, the contract and every payment are untouched.
    /// </summary>
    public async Task<OperationResult<InstallationTechnicianView>> UpdateAssetAsync(Guid technicianUserId, Guid projectId, Guid assetId, AssetCorrectionInput input,
        CancellationToken cancellationToken)
    {
        if (CorrectionRequestFailure<InstallationTechnicianView>(input.ExpectedRevision, input.Reason) is { } invalid) return invalid;
        var a = input.Asset;
        if (!AssetShapeValid(a)) return OperationResult<InstallationTechnicianView>.Fail(CommonErrorCodes.ValidationFailed, AssetShapeMessage);
        var quantityErrors = new Dictionary<string, string[]>();
        AddQuantityErrors(a, "", quantityErrors);
        if (quantityErrors.Count > 0)
            return OperationResult<InstallationTechnicianView>.Fail(InstallationErrorCodes.AssetQuantityInvalid, "The entry mixes a serial number and a quantity incorrectly.",
                quantityErrors);
        var reason = input.Reason!.Trim();

        return await TechnicianActionAsync(technicianUserId, projectId, input.ExpectedRevision, requireAccepted: true, async (p, _, now, token) =>
        {
            var (asset, failure) = await CorrectableAssetAsync(p, assetId, token);
            if (asset is null) return failure!;
            var type = a.AssetType.Trim().ToUpperInvariant();
            var manufacturer = a.Manufacturer.Trim().ToUpperInvariant();
            var serial = a.IsLot ? null : a.SerialNumber!.Trim().ToUpperInvariant();
            var position = Trim(a.PositionCode, 50);
            int? warranty = asset.WarrantyMonths;
            var warrantySource = asset.WarrantySource;
            var warrantyLine = asset.ContractWarrantyItemId;
            if (a.ProductId == asset.ProductId && type == asset.AssetType)
            {
                // Same product and type: the registration's warranty snapshot stays (even if the product left the catalog since).
                if (a.WarrantyMonths is { } months && months != asset.WarrantyMonths)
                    return OperationResult<bool>.Fail(InstallationErrorCodes.AssetProductInvalid, "The asset does not match the catalog.", new Dictionary<string, string[]>
                    {
                        ["warrantyMonths"] = [$"The warranty comes from the catalog product ({asset.WarrantyMonths?.ToString(CultureInfo.InvariantCulture) ?? "none"} months); leave it empty."],
                    });
            }
            else
            {
                var products = a.ProductId is { } id ? await unitOfWork.GetAssetProductsAsync([id], token) : new Dictionary<Guid, AssetCatalogProduct>();
                var productErrors = new Dictionary<string, string[]>();
                AddProductErrors(a, products, "", productErrors);
                if (productErrors.Count > 0) return OperationResult<bool>.Fail(InstallationErrorCodes.AssetProductInvalid, "The asset does not match the catalog.", productErrors);
                if (a.ProductId != asset.ProductId)
                {
                    warranty = a.ProductId is { } pid && products.TryGetValue(pid, out var catalog) ? catalog.WarrantyMonths : null;
                    warrantySource = warranty is null ? null : EquipmentWarrantySources.CatalogProduct;
                }
                // 2026-12-14: the warranty-line link follows the corrected product (same mapping as the registration; never a stale line).
                var schedule = await ManufacturerScheduleAsync(p.ContractId, token);
                if (UnlinkableProblem(type, a.ProductId, schedule) is { } unlinkable)
                    return OperationResult<bool>.Fail(InstallationErrorCodes.AssetProductInvalid, "The asset does not match the catalog.",
                        new Dictionary<string, string[]> { ["productId"] = [unlinkable] });
                var line = WarrantyLineFor(a.ProductId, schedule);
                warrantyLine = line?.Id;
                if (ContractualMonths(line) is { } contractual)
                {
                    warranty = contractual;
                    warrantySource = EquipmentWarrantySources.CatalogProduct;
                }
            }
            if (serial is not null && (serial != asset.SerialNumber || manufacturer != asset.Manufacturer)
                && await unitOfWork.SerialExistsAsync(manufacturer, serial, asset.Id, token))
                return OperationResult<bool>.Fail(InstallationErrorCodes.DuplicateSerial, $"Serial {serial} from {manufacturer} is already registered.");

            var changes = new List<string>();
            void Track<T>(string field, T before, T after)
            {
                if (!EqualityComparer<T>.Default.Equals(before, after)) changes.Add($"{field}: {Show(before)} → {Show(after)}");
            }
            Track("assetType", asset.AssetType, type);
            Track("productId", asset.ProductId, a.ProductId);
            Track("manufacturer", asset.Manufacturer, manufacturer);
            Track("model", asset.Model, a.Model.Trim());
            Track("serialNumber", asset.SerialNumber, serial);
            Track("quantity", asset.Quantity, a.Units);
            Track("positionCode", asset.PositionCode, position);
            Track("warrantyMonths", asset.WarrantyMonths, warranty);
            Track("warrantySource", asset.WarrantySource, warrantySource);
            Track("contractWarrantyItemId", asset.ContractWarrantyItemId, warrantyLine);
            if (changes.Count == 0) return OperationResult<bool>.Fail(InstallationErrorCodes.AssetUnchanged, "The correction repeats the asset's current values; nothing was changed.");
            // Owner rule 2026-12-08: a correction may not raise a PANEL / INVERTER total above the authorized quantity (reducing an over-count stays allowed).
            if (await CorrectionQuantityProblemAsync(p, asset, type, a.ProductId, a.Units, token) is { } exceeded) return exceeded;

            var before = (await EquipmentComparisonAsync(p, token)).Fingerprint;
            asset.AssetType = type;
            asset.ProductId = a.ProductId;
            asset.Manufacturer = manufacturer;
            asset.Model = a.Model.Trim();
            asset.SerialNumber = serial;
            asset.Quantity = a.Units;
            asset.PositionCode = position;
            asset.WarrantyMonths = warranty;
            asset.WarrantySource = warrantySource;
            asset.ContractWarrantyItemId = warrantyLine;
            var superseded = await AfterAssetChangeAsync(p, before, now, token);
            Audit(projectId, InstallationEventTypes.AssetCorrected, technicianUserId,
                $"asset {asset.Id}; rev {p.Revision - 1}→{p.Revision}; {string.Join("; ", changes)}{superseded}; reason: {reason}", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>
    /// Removes one installation asset registered by mistake, under the same conditions as <see cref="UpdateAssetAsync"/>. The row is deleted (it was
    /// never handed over and nothing refers to it: every reference is checked, and the foreign keys restrict deletion), and its full before-image is
    /// kept in the ASSET_REMOVED audit event, so it stops counting for the comparison, the completion, warranties and per-panel packages. Removing it
    /// again answers 404 INSTALLATION_ASSET_NOT_FOUND (or 409 INSTALLATION_STALE_REVISION with the old revision).
    /// </summary>
    public async Task<OperationResult<InstallationTechnicianView>> RemoveAssetAsync(Guid technicianUserId, Guid projectId, Guid assetId, int? expectedRevision,
        string? reason, CancellationToken cancellationToken)
    {
        if (CorrectionRequestFailure<InstallationTechnicianView>(expectedRevision, reason) is { } invalid) return invalid;
        var why = reason!.Trim();
        return await TechnicianActionAsync(technicianUserId, projectId, expectedRevision, requireAccepted: true, async (p, _, now, token) =>
        {
            var (asset, failure) = await CorrectableAssetAsync(p, assetId, token);
            if (asset is null) return failure!;
            var before = (await EquipmentComparisonAsync(p, token)).Fingerprint;
            var image = $"assetType={asset.AssetType}; productId={Show(asset.ProductId)}; manufacturer={asset.Manufacturer}; model={asset.Model}; "
                + $"serialNumber={Show(asset.SerialNumber)}; quantity={asset.Quantity}; positionCode={Show(asset.PositionCode)}; "
                + $"warrantyMonths={Show(asset.WarrantyMonths)} ({Show(asset.WarrantySource)}); registeredAt={asset.RegisteredAt.ToUniversalTime():O}; registeredBy={asset.RegisteredByUserId}";
            unitOfWork.Remove(asset);
            var superseded = await AfterAssetChangeAsync(p, before, now, token);
            Audit(projectId, InstallationEventTypes.AssetRemoved, technicianUserId, $"asset {asset.Id}; rev {p.Revision - 1}→{p.Revision}; was: {image}{superseded}; reason: {why}", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>Revision and reason are required for a correction or removal (the reason is the audit's "why").</summary>
    private static OperationResult<T>? CorrectionRequestFailure<T>(int? expectedRevision, string? reason)
    {
        if (expectedRevision is null)
            return OperationResult<T>.Fail(CommonErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { ["revision"] = ["Send the project revision you read (the 'revision' of the project view)."] });
        if (string.IsNullOrWhiteSpace(reason)) return OperationResult<T>.Fail(InstallationErrorCodes.ReasonRequired, "Explain why the registered asset is corrected or removed.");
        if (reason.Trim().Length > InstallationLimits.MaxCorrectionReasonLength)
            return OperationResult<T>.Fail(CommonErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { ["reason"] = [$"The reason must be at most {InstallationLimits.MaxCorrectionReasonLength} characters."] });
        return null;
    }

    /// <summary>
    /// The tracked asset when it may be corrected now: the project is IN_PROGRESS or REWORK_REQUIRED (frozen once the completion is reported, until a
    /// Manager returns it to rework; final after the handover), the asset belongs to this project, it is an ACTIVE installation registration (not an
    /// after-sales replacement or replaced row) and nothing refers to it. Otherwise the failure.
    /// </summary>
    private async Task<(InstalledAsset? Asset, OperationResult<bool>? Failure)> CorrectableAssetAsync(InstallationProject p, Guid assetId, CancellationToken token)
    {
        if (FrozenFailure(p) is { } frozen) return (null, frozen);
        var asset = await unitOfWork.FindAssetAsync(assetId, true, token);
        if (asset is null || asset.ProjectId != p.Id) return (null, Fail(InstallationErrorCodes.AssetNotFound, "The asset was not found on this project."));
        if (asset.ServiceRequestId is not null || asset.ReplacesAssetId is not null || asset.Status != InstalledAssetStatuses.Active
            || await unitOfWork.IsAssetReferencedAsync(asset.Id, token))
            return (null, Fail(InstallationErrorCodes.AssetProtected,
                "This asset belongs to after-sales history (a replacement, a replaced device or a record that refers to it) and cannot be corrected through the installation."));
        return (asset, null);
    }

    /// <summary>
    /// Saves the asset change, then compares the panel/inverter fingerprint: when it differs from <paramref name="fingerprintBefore"/>, the active
    /// substitution approval (made for the previous comparison) is superseded — kept as history, never rewritten. Returns the audit suffix.
    /// </summary>
    private async Task<string> AfterAssetChangeAsync(InstallationProject p, string fingerprintBefore, DateTimeOffset now, CancellationToken token)
    {
        await unitOfWork.SaveChangesAsync(token);
        var after = (await EquipmentComparisonAsync(p, token)).Fingerprint;
        if (after == fingerprintBefore) return "";
        if (await unitOfWork.GetActiveSubstitutionAsync(p.Id, true, token) is not { } active) return $"; fp {fingerprintBefore}→{after}";
        End(active, EquipmentSubstitutionStatuses.Superseded, now);
        return $"; fp {fingerprintBefore}→{after}; approval {active.Id} superseded";
    }

    /// <summary>The error code a technician asset mutation would return now, or null when it is allowed (same order as the mutation checks).</summary>
    private static string? ModifyBlockedReason(InstallationProject p, InstallationAssignment assignment)
    {
        if (!AssignmentStatuses.IsCurrent(assignment.Status)) return InstallationErrorCodes.InvalidState;
        if (assignment.Status != AssignmentStatuses.Accepted) return InstallationErrorCodes.AssignmentNotAccepted;
        if (p.Status == InstallationStatuses.ReworkRequired && assignment.WorkReportedAt is not null) return InstallationErrorCodes.ReworkScheduleRequired;
        return InstallationStatuses.IsStarted(p.Status) ? null : InstallationErrorCodes.InvalidState;
    }

    /// <summary>The asset type a registration of a catalog product of this type uses.</summary>
    internal static string AssetTypeFor(string productType) => ProductTypes.Normalize(productType) switch
    {
        ProductTypes.SolarPanel => AssetTypes.Panel,
        ProductTypes.Inverter => AssetTypes.Inverter,
        var t when AssetTypes.All.Contains(t) => t,
        _ => "OTHER",
    };

    /// <summary>Audit rows of at most 500 characters: a long detail continues in further rows of the same type ("[2/3] …"), so nothing is cut off.</summary>
    private void Audit(Guid projectId, string type, Guid actor, string detail, DateTimeOffset now)
    {
        const int max = 500, prefix = 8;
        if (detail.Length <= max)
        {
            Event(projectId, type, actor, null, null, detail, now);
            return;
        }
        var parts = new List<string>();
        for (var i = 0; i < detail.Length; i += max - prefix) parts.Add(detail.Substring(i, Math.Min(max - prefix, detail.Length - i)));
        for (var i = 0; i < parts.Count; i++) Event(projectId, type, actor, null, null, $"[{i + 1}/{parts.Count}] {parts[i]}", now);
    }

    private static string Show<T>(T value) => value switch
    {
        null => "∅",
        decimal d => d.ToString("0.###", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "∅",
    };
}
