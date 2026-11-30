using System.Globalization;
using SmartSolar.Modules.Common.Results;
using ProductTypes = SmartSolar.Modules.Catalog.Constants.ProductTypes;
using ProductTrackingKinds = SmartSolar.Modules.Catalog.Constants.ProductTrackingKinds;

namespace SmartSolar.Modules.Installations;

/// <summary>A first record of a material's actual consumption: the project revision read by the client, the catalog product, the quantity and an optional note.</summary>
public sealed record MaterialUsageInput(int? ExpectedRevision, Guid? ProductId, decimal? Quantity, string? Note);

/// <summary>A correction of a recorded consumption: the project revision read by the client, the new quantity and why.</summary>
public sealed record MaterialCorrectionInput(int? ExpectedRevision, decimal? Quantity, string? Reason);

/// <summary>
/// Actual material consumption (2026-12-01). The responsible technician records how much of each physical MATERIAL product (cable, connector, mounting
/// material… — every catalog type that is neither tracked equipment nor a service) was really used, while the installation is IN_PROGRESS or
/// REWORK_REQUIRED, against the project revision. Decimal quantities (3 decimals, like quotation quantities) and 0 are allowed; "not recorded" is the
/// absence of a record. The signed contract is fixed-price: a difference is shown, never charged, refunded, approved or turned into an amendment.
/// </summary>
public sealed partial class InstallationHandlers
{
    /// <summary>Records the actual consumption of one material (contracted, or an additional catalog material). One record per product: a second one is 409.</summary>
    public async Task<OperationResult<ContractedEquipmentView>> RecordMaterialAsync(Guid technicianUserId, Guid projectId, MaterialUsageInput input,
        CancellationToken cancellationToken)
    {
        if (RevisionFailure<ContractedEquipmentView>(input.ExpectedRevision) is { } noRevision) return noRevision;
        if (input.ProductId is not { } productId)
            return OperationResult<ContractedEquipmentView>.Fail(InstallationErrorCodes.MaterialProductInvalid, "Name the catalog product of the material.",
                new Dictionary<string, string[]> { ["productId"] = ["A material record names its catalog product."] });
        if (QuantityFailure<ContractedEquipmentView>(input.Quantity) is { } badQuantity) return badQuantity;
        var note = input.Note?.Trim();
        if (note is { Length: > InstallationLimits.MaxCorrectionReasonLength })
            return OperationResult<ContractedEquipmentView>.Fail(CommonErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { ["note"] = [$"The note must be at most {InstallationLimits.MaxCorrectionReasonLength} characters."] });
        var quantity = input.Quantity!.Value;

        return await MaterialActionAsync(technicianUserId, projectId, input.ExpectedRevision, async (p, now, token) =>
        {
            if (FrozenFailure(p) is { } frozen) return frozen;
            var source = await unitOfWork.GetContractedEquipmentSourceAsync(p.ContractId, token);
            var line = source?.Lines.Where(l => l.ProductId == productId && l.ProductType is not null).OrderBy(l => l.LineNumber).FirstOrDefault();
            var product = (await unitOfWork.GetProductSummariesAsync([productId], token)).GetValueOrDefault(productId);
            string? problem;
            string unit;
            if (line is not null)
            {
                problem = KindProblem(line.ProductType!);
                unit = line.Unit;
            }
            else
            {
                // An additional material must be a current catalog product of a MATERIAL type.
                problem = product is null || !product.InCatalog ? "is not a catalog product" : KindProblem(product.ProductType);
                unit = product?.Unit ?? "";
            }
            if (problem is not null)
                return OperationResult<bool>.Fail(InstallationErrorCodes.MaterialProductInvalid, "The product is not a physical material of this installation.",
                    new Dictionary<string, string[]> { ["productId"] = [$"Product {productId} {problem}."] });
            if (await unitOfWork.FindMaterialUsageAsync(projectId, productId, token) is { } existing)
                return OperationResult<bool>.Fail(InstallationErrorCodes.MaterialAlreadyRecorded, "This material is already recorded on the project; correct the existing record.",
                    new { materialUsageId = existing.Id });
            var usage = new InstallationMaterialUsage
            {
                Id = Guid.NewGuid(), ProjectId = projectId, ProductId = productId, Contracted = line is not null, Unit = unit, Quantity = quantity,
                RecordedByUserId = technicianUserId, RecordedAt = now, UpdatedByUserId = technicianUserId, UpdatedAt = now,
            };
            unitOfWork.Add(usage);
            var contracted = line is null ? "uncontracted" : $"contracted {Show(source!.Lines.Where(l => l.ProductId == productId).Sum(l => l.Quantity))} {unit}";
            Audit(projectId, InstallationEventTypes.MaterialRecorded, technicianUserId,
                $"material {usage.Id}; product {productId}; rev {p.Revision - 1}→{p.Revision}; actual {Show(quantity)} {unit} ({contracted})"
                + (note is { Length: > 0 } ? $"; note: {note}" : ""), now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>Corrects a recorded consumption (reason required). The same quantity again is 409 INSTALLATION_MATERIAL_UNCHANGED.</summary>
    public async Task<OperationResult<ContractedEquipmentView>> CorrectMaterialAsync(Guid technicianUserId, Guid projectId, Guid usageId, MaterialCorrectionInput input,
        CancellationToken cancellationToken)
    {
        if (CorrectionRequestFailure<ContractedEquipmentView>(input.ExpectedRevision, input.Reason) is { } invalid) return invalid;
        if (QuantityFailure<ContractedEquipmentView>(input.Quantity) is { } badQuantity) return badQuantity;
        var quantity = input.Quantity!.Value;
        var reason = input.Reason!.Trim();
        return await MaterialActionAsync(technicianUserId, projectId, input.ExpectedRevision, async (p, now, token) =>
        {
            if (FrozenFailure(p) is { } frozen) return frozen;
            var usage = await unitOfWork.FindMaterialUsageAsync(usageId, true, token);
            if (usage is null || usage.ProjectId != projectId) return Fail(InstallationErrorCodes.MaterialNotFound, "The material record was not found on this project.");
            if (usage.Quantity == quantity) return Fail(InstallationErrorCodes.MaterialUnchanged, "The correction repeats the recorded quantity; nothing was changed.");
            var before = usage.Quantity;
            usage.Quantity = quantity;
            usage.UpdatedByUserId = technicianUserId;
            usage.UpdatedAt = now;
            Audit(projectId, InstallationEventTypes.MaterialCorrected, technicianUserId,
                $"material {usage.Id}; product {usage.ProductId}; rev {p.Revision - 1}→{p.Revision}; quantity: {Show(before)} → {Show(quantity)} {usage.Unit}; reason: {reason}", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>Removes a material record entered by mistake (reason required): the product is "not recorded" again; the audit keeps the removed quantity.</summary>
    public async Task<OperationResult<ContractedEquipmentView>> RemoveMaterialAsync(Guid technicianUserId, Guid projectId, Guid usageId, int? expectedRevision, string? reason,
        CancellationToken cancellationToken)
    {
        if (CorrectionRequestFailure<ContractedEquipmentView>(expectedRevision, reason) is { } invalid) return invalid;
        var why = reason!.Trim();
        return await MaterialActionAsync(technicianUserId, projectId, expectedRevision, async (p, now, token) =>
        {
            if (FrozenFailure(p) is { } frozen) return frozen;
            var usage = await unitOfWork.FindMaterialUsageAsync(usageId, true, token);
            if (usage is null || usage.ProjectId != projectId) return Fail(InstallationErrorCodes.MaterialNotFound, "The material record was not found on this project.");
            unitOfWork.Remove(usage);
            Audit(projectId, InstallationEventTypes.MaterialRemoved, technicianUserId,
                $"material {usage.Id}; product {usage.ProductId}; rev {p.Revision - 1}→{p.Revision}; was: {Show(usage.Quantity)} {usage.Unit} "
                + $"({(usage.Contracted ? "contracted" : "uncontracted")}); recordedAt={usage.RecordedAt.ToUniversalTime():O}; recordedBy={usage.RecordedByUserId}; reason: {why}", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>The responsible-technician mutation transaction (lock, revision, assignment checks), answered with the technician's contracted view.</summary>
    private async Task<OperationResult<ContractedEquipmentView>> MaterialActionAsync(Guid technicianUserId, Guid projectId, int? expectedRevision,
        Func<InstallationProject, DateTimeOffset, CancellationToken, Task<OperationResult<bool>>> change, CancellationToken cancellationToken)
    {
        var result = await MutateTechnicianAsync(technicianUserId, projectId, expectedRevision, requireAccepted: true, (p, _, now, token) => change(p, now, token),
            cancellationToken);
        return result.Succeeded ? await GetContractedEquipmentForTechnicianAsync(technicianUserId, projectId, cancellationToken) : result.As<ContractedEquipmentView>();
    }

    /// <summary>Why a product of this type cannot be recorded as a material, or null when it is a MATERIAL type.</summary>
    private static string? KindProblem(string productType) => ProductTypes.TrackingKindOf(productType) switch
    {
        ProductTrackingKinds.Service => "is a service, not a physical material",
        ProductTrackingKinds.Equipment => $"is tracked equipment ({ProductTypes.Normalize(productType)}): register it as an installed asset",
        _ => null,
    };

    /// <summary>Asset and material changes are allowed only while the work is open (IN_PROGRESS or REWORK_REQUIRED).</summary>
    private static OperationResult<bool>? FrozenFailure(InstallationProject p)
        => InstallationStatuses.IsStarted(p.Status) ? null
            : Fail(InstallationErrorCodes.InvalidState, p.Status == InstallationStatuses.PendingCustomerAcceptance
                ? "The completion report is waiting for its acceptance: installed equipment and materials are frozen. A Manager returns the report to rework to reopen corrections."
                : "Installed equipment and materials are recorded while the installation is in progress or in rework; after the handover use the after-sales process.");

    private static OperationResult<T>? RevisionFailure<T>(int? expectedRevision)
        => expectedRevision is null
            ? OperationResult<T>.Fail(CommonErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { ["revision"] = ["Send the project revision you read (the 'revision' of the project view)."] })
            : null;

    /// <summary>0 ≤ quantity ≤ <see cref="InstallationLimits.MaxMaterialQuantity"/>, at most 3 decimals (no rounding: 25.5 stays 25.5, 1.2345 is refused).</summary>
    private static OperationResult<T>? QuantityFailure<T>(decimal? quantity)
    {
        string? problem = quantity switch
        {
            null => "Give the actual quantity used (0 when none was used).",
            < 0 => "The quantity cannot be negative.",
            > InstallationLimits.MaxMaterialQuantity => $"The quantity must be at most {InstallationLimits.MaxMaterialQuantity.ToString(CultureInfo.InvariantCulture)}.",
            { } q when decimal.Round(q, InstallationLimits.MaterialQuantityScale) != q => $"Use at most {InstallationLimits.MaterialQuantityScale} decimals.",
            _ => null,
        };
        return problem is null ? null
            : OperationResult<T>.Fail(InstallationErrorCodes.MaterialQuantityInvalid, "The material quantity is invalid.",
                new Dictionary<string, string[]> { ["quantity"] = [problem] });
    }
}
