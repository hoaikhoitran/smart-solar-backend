using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Common.Time;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Scheduling.Domain;

namespace SmartSolar.Modules.AfterSales;

public sealed record PickupItemInput(Guid AssetId, Guid ServiceItemId, string? PhysicalCondition, string? ReportedFault, Guid? EquipmentPhotoFileId,
    Guid? SerialLabelPhotoFileId);

/// <summary>The technician's pickup: destination, optional expected return and notes, the technician's acknowledgment and the affected devices only.</summary>
public sealed record CreatePickupInput(string? DestinationType, string? DestinationName, DateTimeOffset? ExpectedReturnAt, string? Notes, bool TechnicianAcknowledged,
    IReadOnlyList<PickupItemInput>? Items);

/// <summary>The serial read on the device brought back, with a photo of the device and of its serial label.</summary>
public sealed record ReturnVerificationInput(string? ReturnedSerialNumber, Guid? ReturnPhotoFileId, Guid? SerialLabelPhotoFileId, string? Note);

/// <summary>
/// Manager: the off-site result. REPAIRED (device back at the company), or NOT_REPAIRED (repair failed: <paramref name="EvidenceFileId"/> — the manufacturer's /
/// workshop's verified evidence — and <paramref name="OriginalDisposition"/> — what happened to the original device — are required; replacement handling starts).
/// </summary>
public sealed record OffSiteOutcomeInput(string? RepairOutcome, DateTimeOffset? ReceivedBackAt, string? Note, Guid? EvidenceFileId = null, string? OriginalDisposition = null);

/// <summary>Manager: off-site tracking facts of a receipt (not pickup facts): the destination's reference number and the expected return date.</summary>
public sealed record OffSiteTrackingInput(string? ManufacturerReference, DateTimeOffset? ExpectedReturnAt, int ExpectedRevision);

/// <summary>Manager: approves a manufacturer replacement of one picked-up device, with the manufacturer's supporting evidence (verified photo/scan).</summary>
/// <param name="ProductId">PURCHASED replacement only: the catalog product sold (its active manufacturer policy becomes the new device's warranty commitment).</param>
/// <param name="ReadyForReturn">The replacement device is physically at SmartSolar (default true): the customer may book the return installation. False = it
/// is still with the manufacturer; mark it ready later (<c>ready-for-return</c>).</param>
public sealed record ReplacementApprovalInput(string? Manufacturer, string? Model, string? SerialNumber, string? Specifications, string? Reason, Guid? EvidenceFileId,
    Guid? ProductId = null, bool? ReadyForReturn = null);


/// <summary>
/// The customer's return appointment request for devices that are ready to return (repaired, replaced or returned unrepaired): the preferred time; staff schedule
/// the visit with the existing dispatch. <paramref name="PickupItemIds"/> empty = every ready device of the request that is not booked yet.
/// </summary>
public sealed record ReturnBookingInput(IReadOnlyList<Guid>? PickupItemIds, DateTimeOffset? PreferredStartsAt, string? Note);

/// <summary>
/// The paid replacement purchase opened from the equipment-return visit (2026-12-13): a REPLACEMENT_PURCHASE survey request, COMPLETED at once with its own
/// survey report (<see cref="SurveyReportId"/>) reusing the original installation's survey (2026-12-21: no survey appointment). Next steps with
/// <see cref="SurveyRequestId"/>: the existing Flow 2 — quotation cart → issue → customer's decision recorded by the technician (AGREED creates the new
/// contract), contract finalization, customer signature, Manager countersignature, 30% deposit, installation, acceptance, 70% balance.
/// <see cref="AppointmentId"/> is set only for a purchase opened before 2026-12-21 (returned by the idempotent call).
/// </summary>
public sealed record ReplacementPurchaseView(Guid SurveyRequestId, Guid? AppointmentId, bool Created, Guid OriginServiceRequestId, Guid OriginPickupItemId,
    Guid OriginalAssetId, string OriginalSerialNumber, Guid OriginalContractId, Guid PropertySiteId, Guid? SurveyReportId = null, string? SurveyRequestStatus = null);

/// <summary>Identifies one physical unit of a count-based lot: its real serial read on the device, with a device photo and a serial-label photo.</summary>
public sealed record DeviceIdentificationInput(Guid LotAssetId, string? SerialNumber, Guid? DevicePhotoFileId, Guid? SerialLabelPhotoFileId);

/// <summary>The identified device and what is left of its lot (null when the lot's last unit was identified in place).</summary>
public sealed record IdentifiedDeviceView(AssetView Device, AssetView? RemainingLot);

/// <summary>The serial read on a device on site, compared with the visit's installation.</summary>
public sealed record SerialCheckInput(string? SerialNumber, string? Manufacturer);

public static class SerialCheckResults
{
    /// <summary>A registered device of this installation.</summary>
    public const string Match = "MATCH";
    /// <summary>Registered on another installation: never processed here (no detail of the other installation is returned).</summary>
    public const string OtherInstallation = "OTHER_INSTALLATION";
    /// <summary>Not registered anywhere (or only on a lot without serials): identify it from the lot, or investigate.</summary>
    public const string NotRegistered = "NOT_REGISTERED";
}

/// <summary>Result of a serial check; <see cref="Asset"/> only for a MATCH.</summary>
public sealed record SerialCheckView(string Result, string SerialNumber, AssetView? Asset);


/// <summary>
/// Off-site warranty and repair of registered devices (2026-12-08, revised 2026-12-12), inside the existing FAULT request workflow. The assigned technician on
/// an IN_PROGRESS repair visit decides that a device must go off site (no Manager approval of the method) and picks it up with a photo of the device and of its
/// serial label; the customer acknowledges the receipt in the app before the equipment leaves. While off site, the device is UNDER_REPAIR on the receipt (the
/// asset row and its status are never changed). Three outcomes, each ending with a customer-booked return visit: REPAIRED (original reinstalled, customer
/// acceptance), an approved replacement (free only when the replacement eligibility is ELIGIBLE, otherwise a paid replacement item; the new device inherits the
/// original's contractual dates; customer acceptance), or the unrepaired original handed back (customer receipt confirmation, device non-operational). The
/// technician verifies the returned serial against the original or the approved replacement: an unexplained mismatch is refused and audited. Location never
/// decides who pays: the item's coverage (Manager decision, quotation and payment) does.
/// </summary>
public sealed class EquipmentPickupHandlers(IAfterSalesUnitOfWork data, FileService files, AfterSalesViews views, WorkingCalendar calendar, TimeProvider time,
    WarrantyDiagnosisService? diagnosis = null)
{
    // ================================================================== technician

    public async Task<OperationResult<IReadOnlyList<PickupReceiptView>>> ListForTechnicianAsync(Guid technicianUserId, Guid visitId, CancellationToken cancellationToken)
    {
        var visit = await data.FindVisitAsync(visitId, false, cancellationToken);
        if (visit is null || visit.TechnicianUserId != technicianUserId)
            return OperationResult<IReadOnlyList<PickupReceiptView>>.Fail(AfterSalesErrorCodes.VisitNotFound, "Visit was not found.");
        var request = (await data.FindRequestAsync(visit.RequestId, false, cancellationToken))!;
        return OperationResult<IReadOnlyList<PickupReceiptView>>.Ok(await views.PickupReceiptsAsync(request, forStaff: false, cancellationToken));
    }

    /// <summary>
    /// Creates a pickup receipt (PENDING_ACKNOWLEDGEMENT) during the assigned technician's own IN_PROGRESS repair or rework visit of the request. Every device
    /// must be a registered serialised ACTIVE asset of the request's installation and the device of an AUTHORIZED item of the request (its own asset, or a unit
    /// identified from the item's count-based lot), with a classified diagnosis for structured items, not already off site, with two verified SERVICE_EVIDENCE
    /// photos uploaded by the technician (device and serial label, each used once). The technician decides the off-site repair (2026-12-12): no Manager
    /// approval of the repair method; coverage, free replacement and chargeable work are decided separately and are never implied by the pickup.
    /// </summary>
    public async Task<OperationResult<PickupReceiptView>> CreateAsync(Guid technicianUserId, Guid visitId, CreatePickupInput input, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var destination = input.DestinationType?.Trim().ToUpperInvariant();
        if (destination is null || !RepairDestinations.All.Contains(destination)) errors["destinationType"] = [$"One of {string.Join(", ", RepairDestinations.All)}."];
        var destinationName = Text.Trim(input.DestinationName, 200);
        if (destinationName is null) errors["destinationName"] = ["Name the workshop, manufacturer or service center (at most 200 characters)."];
        if (!input.TechnicianAcknowledged) errors["technicianAcknowledged"] = ["The technician confirms taking the listed devices."];
        var items = input.Items ?? [];
        if (items.Count is < 1 or > EquipmentPickupLimits.MaxItemsPerReceipt) errors["items"] = [$"List 1 to {EquipmentPickupLimits.MaxItemsPerReceipt} affected devices."];
        else if (items.Select(i => i.AssetId).Distinct().Count() != items.Count) errors["items"] = ["A device appears twice."];
        for (var i = 0; i < items.Count; i++)
        {
            if (Text.Trim(items[i].PhysicalCondition, 500) is null) errors[$"items[{i}].physicalCondition"] = ["Describe the device's physical condition (at most 500 characters)."];
            if (Text.Trim(items[i].ReportedFault, 1000) is null) errors[$"items[{i}].reportedFault"] = ["Describe the fault (at most 1000 characters)."];
        }
        if (errors.Count > 0) return Invalid<PickupReceiptView>(errors);
        if (items.Any(i => i.EquipmentPhotoFileId is null || i.SerialLabelPhotoFileId is null))
            return OperationResult<PickupReceiptView>.Fail(AfterSalesErrorCodes.EvidenceRequired, "Every device needs a photo of the device and a photo of its serial label.");
        var fileIds = items.SelectMany(i => new[] { i.EquipmentPhotoFileId!.Value, i.SerialLabelPhotoFileId!.Value }).ToList();
        if (fileIds.Distinct().Count() != fileIds.Count) return Invalid<PickupReceiptView>("items", "Each photo proves one fact of one device: use a different photo each time.");
        if (await EvidenceProblemAsync(fileIds, technicianUserId, cancellationToken) is { } evidenceProblem) return evidenceProblem.As<PickupReceiptView>();

        Guid receiptId = Guid.Empty;
        var result = await RunAsync(async token =>
        {
            var (visit, request, problem) = await OpenVisitAsync(technicianUserId, visitId, token);
            if (problem is not null) return problem;
            var serviceItems = await data.ListItemsAsync(request!.Id, false, token);
            var assets = (await data.ListAssetsAsync(request.ProjectId, false, token)).ToDictionary(a => a.Id);
            var active = (await data.ListActivePickupItemsForAssetsAsync(items.Select(i => i.AssetId).ToList(), token)).Select(i => i.AssetId).ToHashSet();
            var coverages = new List<string>();
            foreach (var input1 in items)
            {
                var item = serviceItems.FirstOrDefault(s => s.Id == input1.ServiceItemId);
                if (item is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.ItemNotFound, "Item was not found.");
                // 2026-12-12: the assigned technician decides that a device needs off-site inspection or repair; no Manager approval of the repair METHOD is
                // needed any more. Every other rule stays: the work is authorized (coverage decided automatically since 2026-12-14, chargeable work agreed and paid), the
                // diagnosis is classified, and the item names the device. Taking it authorizes nothing else (no free replacement, no new chargeable work).
                if (item.Status != ItemStatuses.Authorized)
                    return Bad("Only authorized work can be taken off site: the warranty entitlement must be decided (supply the missing inspection facts) and chargeable work is accepted and paid first.");
                if (item.DiagnosisState is not null && item.DiagnosisState != DiagnosisStates.Classified)
                    return OperationResult<bool>.Fail(AfterSalesErrorCodes.DiagnosisUnresolved,
                        $"The diagnosis of this item is {item.DiagnosisState}: it must be classified with a registered fault code first.");
                if (item.AssetId is null)
                    return Bad("This item does not name a device (workmanship work): only the diagnosed device of an item can be taken off site.");
                if (!assets.TryGetValue(input1.AssetId, out var asset))
                    return OperationResult<bool>.Fail(AfterSalesErrorCodes.AssetNotFound, "The device is not a registered asset of this installation.");
                // The item names this device, or a count-based lot of the same product the device was identified from (diagnosis "one of the lot").
                if (item.AssetId is { } itemAsset && itemAsset != asset.Id
                    && !(assets.TryGetValue(itemAsset, out var lot) && lot.SerialNumber is null && lot.ProductId == asset.ProductId && lot.Manufacturer == asset.Manufacturer))
                    return Bad("The device is not the one diagnosed in this item.");
                if (asset.Status != InstalledAssetStatuses.Active) return Bad("Only an active device can be picked up (it was replaced or is waiting for acceptance).");
                if (asset.SerialNumber is null)
                    return OperationResult<bool>.Fail(AfterSalesErrorCodes.AssetNotSerialised,
                        "This row is a lot confirmed by count without serial numbers: only a registered serialised device can be picked up.");
                if (active.Contains(asset.Id))
                    return OperationResult<bool>.Fail(AfterSalesErrorCodes.EquipmentAlreadyOffSite, $"Device {asset.SerialNumber} is already in an active off-site repair.");
                coverages.Add(item.Coverage);
            }

            var now = time.GetUtcNow();
            var receipt = new EquipmentPickupReceipt
            {
                Id = Guid.NewGuid(), ReceiptNumber = NewReceiptNumber(now), RequestId = request.Id, VisitId = visit!.Id,
                Purpose = coverages.All(OffSiteLabels.IsWarranty) ? PickupPurposes.Warranty : PickupPurposes.Repair,
                DestinationType = destination!, DestinationName = destinationName!, ExpectedReturnAt = input.ExpectedReturnAt?.ToUniversalTime(),
                Notes = Text.Trim(input.Notes, 1000), Status = PickupReceiptStatuses.PendingAcknowledgement, PickedUpAt = now, TechnicianAcknowledgedAt = now,
                CreatedAt = now, UpdatedAt = now,
            };
            receiptId = receipt.Id;
            data.Add(receipt);
            foreach (var input1 in items)
            {
                var asset = assets[input1.AssetId];
                var photo = Evidence(request.Id, visit.Id, input1.EquipmentPhotoFileId!.Value, $"pickup {receipt.ReceiptNumber}: device {asset.SerialNumber}", technicianUserId, now);
                var label = Evidence(request.Id, visit.Id, input1.SerialLabelPhotoFileId!.Value, $"pickup {receipt.ReceiptNumber}: serial label {asset.SerialNumber}", technicianUserId, now);
                data.Add(new EquipmentPickupItem
                {
                    Id = Guid.NewGuid(), ReceiptId = receipt.Id, AssetId = asset.Id, ServiceItemId = input1.ServiceItemId, OriginalManufacturer = asset.Manufacturer,
                    OriginalModel = asset.Model, OriginalSerialNumber = asset.SerialNumber!, PhysicalCondition = Text.Trim(input1.PhysicalCondition, 500)!,
                    ReportedFault = Text.Trim(input1.ReportedFault, 1000)!, EquipmentPhotoEvidenceId = photo.Id, SerialLabelEvidenceId = label.Id,
                    Status = PickupItemStatuses.UnderRepair, UpdatedAt = now,
                });
            }
            // 2026-12-14: the free-replacement entitlement of each device is evaluated on its contractual snapshot at the incident date and stored before the
            // device leaves (decided by the backend, never by a Manager); it is finalized if the off-site repair fails.
            var tracked = await data.ListItemsAsync(request!.Id, true, token);
            foreach (var serviceItemId in items.Select(i => i.ServiceItemId).Distinct())
                if (tracked.FirstOrDefault(t => t.Id == serviceItemId) is { } evaluated)
                {
                    var entitlement = await FreeReplacementAsync(request, evaluated, token);
                    evaluated.UpdatedAt = now;
                    AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "FREE_REPLACEMENT_EVALUATED", technicianUserId,
                        $"item {evaluated.Id} at pickup: {entitlement.Basis}; {entitlement.Evaluation?.Result ?? (entitlement.Entitled ? "ELIGIBLE" : "NOT_ELIGIBLE")}"
                        + (entitlement.Evaluation is { } e ? $" ({string.Join(", ", e.ReasonCodes)})" : ""), now);
                }
            Touch(request!, now);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "EQUIPMENT_PICKUP_CREATED", technicianUserId,
                $"{receipt.ReceiptNumber}: {string.Join(", ", items.Select(i => assets[i.AssetId].SerialNumber))} → {destination} {destinationName}", now);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "EQUIPMENT_PICKUP_ACKNOWLEDGEMENT_REQUESTED",
                $"{request.RequestNumber}: please check and acknowledge pickup receipt {receipt.ReceiptNumber} ({items.Count} device(s)).", now, request.Id);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return result.Succeeded ? await ReceiptViewAsync(receiptId, forStaff: false, cancellationToken) : result.As<PickupReceiptView>();
    }

    /// <summary>Withdraws a receipt the customer has not acknowledged yet (the devices never left): reason required, the receipt is kept as CANCELLED.</summary>
    public async Task<OperationResult<PickupReceiptView>> CancelAsync(Guid technicianUserId, Guid visitId, Guid receiptId, string? reason, CancellationToken cancellationToken)
    {
        var why = Text.Trim(reason, 500);
        if (why is null) return OperationResult<PickupReceiptView>.Fail(AfterSalesErrorCodes.ReasonRequired, "Say why the pickup is withdrawn.");
        var result = await RunAsync(async token =>
        {
            var visit = await data.FindVisitAsync(visitId, false, token);
            if (visit is null || visit.TechnicianUserId != technicianUserId) return NotFound(AfterSalesErrorCodes.VisitNotFound, "Visit was not found.");
            var receipt = await data.FindPickupReceiptAsync(receiptId, true, token);
            if (receipt is null || receipt.VisitId != visitId) return NotFound(AfterSalesErrorCodes.PickupReceiptNotFound, "Pickup receipt was not found.");
            if (receipt.Status != PickupReceiptStatuses.PendingAcknowledgement) return Bad("Only a receipt the customer has not acknowledged can be withdrawn.");
            var request = (await data.FindRequestAsync(receipt.RequestId, true, token))!;
            var now = time.GetUtcNow();
            receipt.Status = PickupReceiptStatuses.Cancelled;
            receipt.CancelledAt = now;
            receipt.CancellationReason = why;
            receipt.UpdatedAt = now;
            receipt.Revision++;
            foreach (var item in await data.ListPickupItemsAsync([receipt.Id], true, token))
            {
                item.Status = PickupItemStatuses.Cancelled;
                item.UpdatedAt = now;
            }
            Touch(request, now);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "EQUIPMENT_PICKUP_CANCELLED", technicianUserId, $"{receipt.ReceiptNumber}: {why}", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return result.Succeeded ? await ReceiptViewAsync(receiptId, forStaff: false, cancellationToken) : result.As<PickupReceiptView>();
    }

    /// <summary>
    /// Verifies and reinstalls a returned device during the technician's own IN_PROGRESS repair or rework visit of the same request, once a Manager recorded
    /// that it is back (outcome). The typed serial must be the original serial, or, when the manufacturer replaced the device, exactly the Manager-approved
    /// replacement serial (a new PENDING_ACCEPTANCE asset replacing the original, activated by the customer's final acceptance as for any replacement).
    /// Anything else is refused (409 AFTER_SALES_SERIAL_MISMATCH) and the attempt is written to the request history. Two verified photos are required.
    /// </summary>
    public async Task<OperationResult<PickupReceiptView>> VerifyReturnAsync(Guid technicianUserId, Guid visitId, Guid pickupItemId, ReturnVerificationInput input,
        CancellationToken cancellationToken)
    {
        var returned = Text.Trim(input.ReturnedSerialNumber, 100);
        if (returned is null) return Invalid<PickupReceiptView>("returnedSerialNumber", "Type the serial number read on the device (at most 100 characters).");
        if (input.ReturnPhotoFileId is null || input.SerialLabelPhotoFileId is null)
            return OperationResult<PickupReceiptView>.Fail(AfterSalesErrorCodes.EvidenceRequired, "Add a photo of the returned device and a photo of its serial label.");
        if (input.ReturnPhotoFileId == input.SerialLabelPhotoFileId) return Invalid<PickupReceiptView>("serialLabelPhotoFileId", "Use two different photos.");
        if (await EvidenceProblemAsync([input.ReturnPhotoFileId.Value, input.SerialLabelPhotoFileId.Value], technicianUserId, cancellationToken) is { } evidenceProblem)
            return evidenceProblem.As<PickupReceiptView>();

        Guid receiptId = Guid.Empty;
        (Guid RequestId, string Detail)? mismatch = null;
        var result = await RunAsync(async token =>
        {
            var (visit, request, problem) = await OpenVisitAsync(technicianUserId, visitId, token);
            if (problem is not null) return problem;
            var item = await data.FindPickupItemAsync(pickupItemId, true, token);
            var receipt = item is null ? null : await data.FindPickupReceiptAsync(item.ReceiptId, true, token);
            if (item is null || receipt is null || receipt.RequestId != request!.Id)
                return NotFound(AfterSalesErrorCodes.PickupItemNotFound, "Pickup item was not found.");
            receiptId = receipt.Id;
            if (receipt.Status != PickupReceiptStatuses.Confirmed || item.Status != PickupItemStatuses.UnderRepair)
                return Bad("This device is not off site (the pickup was not acknowledged, was cancelled, or the device was already returned).");
            if (item.RepairOutcome is null) return Bad("A Manager must first record that the device is back and its repair outcome.");
            var unrepairedReturn = item.RepairOutcome == OffSiteRepairOutcomes.NotRepaired && item.UnrepairedReturnAuthorizedAt is not null;
            if (item.RepairOutcome == OffSiteRepairOutcomes.NotRepaired && !unrepairedReturn)
                return Bad("The repair failed and no return was decided yet: a Manager approves a replacement or authorizes the unrepaired return first.");
            if (item.ReturnReadyAt is null)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ReturnNotReady, "The device to return is not at SmartSolar yet (not marked ready for return).");

            var replaced = item.RepairOutcome == OffSiteRepairOutcomes.ReplacedByManufacturer;
            var expected = replaced ? item.ReplacementSerialNumber! : item.OriginalSerialNumber;
            if (!SameSerial(returned, expected))
            {
                mismatch = (request.Id, $"pickup item {item.Id} ({receipt.ReceiptNumber}): expected {expected}{(replaced ? " (registered replacement)" : " (original)")}, typed {returned}");
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.SerialMismatch,
                    replaced
                        ? "The serial is not the registered replacement device. The device was not accepted."
                        : "The serial is not the original device's serial. A different device must first be registered as the replacement device.",
                    new { expectedSerialNumber = expected, returnedSerialNumber = returned });
            }

            var now = time.GetUtcNow();
            var photo = Evidence(request.Id, visit!.Id, input.ReturnPhotoFileId!.Value, $"return {receipt.ReceiptNumber}: device {returned}", technicianUserId, now);
            var label = Evidence(request.Id, visit.Id, input.SerialLabelPhotoFileId!.Value, $"return {receipt.ReceiptNumber}: serial label {returned}", technicianUserId, now);
            item.ReturnedSerialNumber = returned;
            item.ReturnVisitId = visit.Id;
            item.ReturnPhotoEvidenceId = photo.Id;
            item.ReturnSerialLabelEvidenceId = label.Id;
            item.ReturnedByUserId = technicianUserId;
            item.HandedBackAt = now;
            // An unrepaired device is handed back, never "reinstalled" as working (no installation of a defective device is required or recorded).
            item.ReinstalledAt = unrepairedReturn ? null : now;
            item.UpdatedAt = now;
            if (replaced)
            {
                var original = (await data.FindAssetAsync(item.AssetId, false, token))!;
                if (await data.SerialExistsAsync(item.ReplacementManufacturer!, item.ReplacementSerialNumber!, null, token))
                    return OperationResult<bool>.Fail(AfterSalesErrorCodes.DuplicateSerial, $"Serial {item.ReplacementSerialNumber} of {item.ReplacementManufacturer} is already registered.");
                // Same lineage as an on-site replacement: the original stays (REPLACED once the customer accepts), the new device waits for that acceptance.
                // Owner rule 2026-12-08: the replacement continues the original's remaining warranty (same start and end, never restarted or extended).
                var replacementId = Guid.NewGuid();
                // A PURCHASED device gets the agreed product commitment (active manufacturer policy of the sold product, starting at the customer's acceptance),
                // never the old device's remaining warranty; without a product / policy its warranty stays unknown (recorded), nothing is invented.
                Warranty.ContractWarrantyItem? purchasedWarranty = null;
                if (item.ReplacementFunding == ReplacementFundings.Purchased && item.ReplacementProductId is { } soldProduct && diagnosis is not null)
                    purchasedWarranty = await diagnosis.SnapshotReplacementProductAsync(request, replacementId, soldProduct, original.AssetType, now, token);
                var purchased = item.ReplacementFunding == ReplacementFundings.Purchased;
                var replacement = new InstalledAsset
                {
                    Id = replacementId, ProjectId = original.ProjectId, AssetType = original.AssetType, ProductId = item.ReplacementProductId, Manufacturer = item.ReplacementManufacturer!,
                    Model = item.ReplacementModel!, SerialNumber = item.ReplacementSerialNumber, PositionCode = original.PositionCode,
                    Status = InstalledAssetStatuses.PendingAcceptance, ReplacesAssetId = original.Id, ServiceRequestId = request.Id,
                    Specifications = item.ReplacementSpecifications, RegisteredByUserId = technicianUserId, RegisteredAt = now,
                    WarrantyMonths = purchased ? purchasedWarranty?.DurationMonths : original.WarrantyMonths,
                    WarrantySource = purchased ? (purchasedWarranty is null ? null : EquipmentWarrantySources.CatalogProduct) : original.WarrantySource,
                    WarrantyStartsAt = purchased ? null : original.WarrantyStartsAt, WarrantyEndsAt = purchased ? null : original.WarrantyEndsAt,
                    ContractWarrantyItemId = purchased ? purchasedWarranty?.Id : original.ContractWarrantyItemId,
                    ReplacementFunding = item.ReplacementFunding,
                };
                if (purchased && purchasedWarranty is null)
                    AfterSalesHistory.Record(data, EventSubjects.Asset, replacementId, "REPLACEMENT_WARRANTY_NOT_DETERMINED", technicianUserId,
                        "purchased replacement without an agreed product warranty policy: no warranty is assumed", now);
                data.Add(replacement);
                item.ReplacementAssetId = replacement.Id;
                item.Status = PickupItemStatuses.Replaced;
                AfterSalesHistory.Record(data, EventSubjects.Asset, original.Id, "ASSET_REPLACEMENT_RECORDED", technicianUserId,
                    $"{original.SerialNumber} → {replacement.SerialNumber} (manufacturer replacement, {receipt.ReceiptNumber}, {request.RequestNumber})", now);
            }
            else
            {
                item.Status = PickupItemStatuses.Returned;
                if (unrepairedReturn)
                {
                    // The original device goes back unrepaired: its item is declined (never DONE / "repaired"), custody ends with the verified return.
                    var serviceItem = (await data.ListItemsAsync(request.Id, true, token)).FirstOrDefault(i => i.Id == item.ServiceItemId);
                    if (serviceItem is not null)
                    {
                        serviceItem.Status = ItemStatuses.Declined;
                        serviceItem.WorkResult = Text.Trim($"Returned unrepaired: {item.UnrepairedReturnReason}", 2000);
                        serviceItem.UpdatedAt = now;
                    }
                    // Confirmed non-operational: kept as the customer's device and history, excluded from per-panel package eligibility.
                    var asset = await data.FindAssetAsync(item.AssetId, true, token);
                    if (asset is not null)
                    {
                        asset.NonOperationalSince = now;
                        asset.NonOperationalReason = Text.Trim($"Off-site repair failed ({receipt.ReceiptNumber}): {item.UnrepairedReturnReason}", 1000);
                    }
                    AfterSalesHistory.Record(data, EventSubjects.Asset, item.AssetId, "RETURNED_UNREPAIRED", technicianUserId, $"{receipt.ReceiptNumber}: {returned}", now);
                    AfterSalesHistory.Notify(data, request.CustomerUserId, "EQUIPMENT_RETURN_RECEIPT_REQUESTED",
                        $"{request.RequestNumber}: thiết bị {returned} đã được trả lại (chưa sửa được); vui lòng xác nhận đã nhận lại thiết bị.", now, request.Id);
                }
                else if (await data.FindAssetAsync(item.AssetId, true, token) is { NonOperationalSince: not null } repairedAsset)
                {
                    // A device repaired later is operational again.
                    repairedAsset.NonOperationalSince = null;
                    repairedAsset.NonOperationalReason = null;
                }
            }
            receipt.UpdatedAt = now;
            receipt.Revision++;
            Touch(request, now);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "EQUIPMENT_RETURN_VERIFIED", technicianUserId,
                $"{receipt.ReceiptNumber}: {returned} {(unrepairedReturn ? "handed back unrepaired" : "reinstalled")} ({item.RepairOutcome})"
                + (Text.Trim(input.Note, 500) is { } note ? $"; {note}" : ""), now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);

        if (mismatch is { } m) await RecordMismatchAsync(m.RequestId, technicianUserId, m.Detail, cancellationToken);
        return result.Succeeded ? await ReceiptViewAsync(receiptId, forStaff: false, cancellationToken) : result.As<PickupReceiptView>();
    }

    /// <summary>
    /// Technician, during their own started return visit of the request — or (2026-12-21) after that visit, which handed the device back unrepaired, was
    /// reported (the visit is only read, never reopened): the customer agreed to BUY a new device to replace one that could not be repaired. Opens the new
    /// commercial transaction as the existing Flow 2 — a REPLACEMENT_PURCHASE survey request for the same site, linked to the original request and pickup
    /// item, COMPLETED at once with its own survey reusing the original installation's survey (no appointment, no new site survey, never the bill of
    /// materials) when that survey is reusable and the technician states that no structural, electrical or configuration change is needed
    /// (<paramref name="changesRequired"/> <c>[]</c>); otherwise nothing is opened (<see cref="AfterSalesErrorCodes.ReplacementSurveyRequired"/>: a new
    /// installation survey is needed). The original contract, its quantity, warranty and payments are never changed; the new device belongs to the new
    /// contract. Idempotent: an open replacement purchase of the device is returned (one per device; a declined / withdrawn one can be followed by a new one).
    /// A free warranty replacement is never sold this way.
    /// </summary>
    public async Task<OperationResult<ReplacementPurchaseView>> StartReplacementPurchaseAsync(Guid technicianUserId, Guid visitId, Guid pickupItemId,
        IReadOnlyList<string>? changesRequired, CancellationToken cancellationToken)
    {
        if (OnSiteSurveys.ReplacementSurveyReuse.ChangesProblem(changesRequired) is { } changes)
            return OperationResult<ReplacementPurchaseView>.Fail(AfterSalesErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { ["changesRequired"] = [changes] });
        ReplacementPurchaseView? view = null;
        var result = await RunAsync(async token =>
        {
            var (visit, request, problem) = await OpenVisitAsync(technicianUserId, visitId, token);
            if (problem is not null)
            {
                // The return visit that handed this device back was already reported: the purchase may still be opened from it.
                var reported = await data.FindVisitAsync(visitId, false, token);
                var returnedItem = reported is { Status: VisitStatuses.Reported } && reported.TechnicianUserId == technicianUserId
                    ? await data.FindPickupItemAsync(pickupItemId, false, token) : null;
                if (returnedItem?.ReturnVisitId != visitId) return problem;
                visit = reported;
                request = (await data.FindRequestAsync(reported!.RequestId, true, token))!;
                // The request usually closes NOT_COMPLETED / RETURNED_UNREPAIRED once the customer confirms the return, which is when the customer decides to
                // buy: the purchase never changes the request, so a completed request still allows it; a withdrawn or duplicate request never does.
                if (request.Status is ServiceRequestStatuses.Cancelled or ServiceRequestStatuses.ClosedDuplicate)
                    return Bad("The request was cancelled or closed as a duplicate: no purchase is opened from it.");
            }
            var item = await data.FindPickupItemAsync(pickupItemId, false, token);
            var receipt = item is null ? null : await data.FindPickupReceiptAsync(item.ReceiptId, false, token);
            if (item is null || receipt is null || receipt.RequestId != request!.Id || receipt.Status != PickupReceiptStatuses.Confirmed)
                return NotFound(AfterSalesErrorCodes.PickupItemNotFound, "Pickup item was not found.");
            var installation = await data.GetInstallationAsync(request.ProjectId, token);
            if (installation is null) return Bad("The request has no installation.");
            // One open purchase per device, whatever its origin (this pickup, or opened on site during another visit — 2026-12-18).
            if (((await data.ListReplacementPurchasesAsync([item.Id], token)).FirstOrDefault(p => p.IsOpen)
                 ?? (await data.ListReplacementPurchasesForAssetsAsync([item.AssetId], token)).FirstOrDefault(p => p.IsOpen)) is { } open)
            {
                view = new ReplacementPurchaseView(open.SurveyRequestId, open.AppointmentId, false, request.Id, item.Id, item.AssetId, item.OriginalSerialNumber,
                    installation.ContractId, request.PropertySiteId, open.SurveyReportId, open.SurveyRequestStatus);
                return OperationResult<bool>.Fail(Noop, "already open");
            }
            // Only for a device that could not be repaired and goes back unrepaired (the existing unrepaired-return workflow); a free warranty replacement or
            // a replacement already approved / paid in the previous flow is never sold again.
            if (item.RepairOutcome != OffSiteRepairOutcomes.NotRepaired || item.UnrepairedReturnAuthorizedAt is null || item.ReplacementSerialNumber is not null)
                return Bad("A replacement is sold only for a device that could not be repaired and is returned unrepaired (authorize the unrepaired return first).");
            if (item.Status is not (PickupItemStatuses.UnderRepair or PickupItemStatuses.Returned))
                return Bad("The pickup of this device is not active.");
            if (item.ReplacementServiceItemId is { } legacyId
                && (await data.ListItemsAsync(request.Id, false, token)).FirstOrDefault(i => i.Id == legacyId) is { Status: ItemStatuses.Authorized or ItemStatuses.Done })
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ReplacementPurchaseExists,
                    "A replacement of this device was already agreed and paid in the previous replacement flow: it is completed there, not sold again.");

            var now = time.GetUtcNow();
            var (surveyRequest, report, opening) = await ReplacementPurchaseOpening.OpenAsync(data, technicianUserId, request, installation, item.AssetId,
                item.OriginalSerialNumber, item.ServiceItemId, item.Id, changesRequired!, null, $"{receipt.ReceiptNumber} (return visit {visit!.Id})", now, token);
            if (opening is not null) return opening;
            view = new ReplacementPurchaseView(surveyRequest!.Id, null, true, request.Id, item.Id, item.AssetId, item.OriginalSerialNumber, installation.ContractId,
                request.PropertySiteId, report!.Id, surveyRequest.Status.ToString());
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        if (result.Succeeded || result.ErrorCode == Noop) return OperationResult<ReplacementPurchaseView>.Ok(view!);
        if (result.ErrorCode == AfterSalesErrorCodes.ReplacementPurchaseRace)
            // A concurrent request opened it first: return that one.
            return await StartReplacementPurchaseAsync(technicianUserId, visitId, pickupItemId, changesRequired, cancellationToken);
        return result.As<ReplacementPurchaseView>();
    }

    // ================================================================== customer

    public async Task<OperationResult<IReadOnlyList<PickupReceiptView>>> ListForCustomerAsync(Guid customerUserId, Guid requestId, CancellationToken cancellationToken)
    {
        var request = await data.FindRequestAsync(requestId, false, cancellationToken);
        if (request is null || request.CustomerUserId != customerUserId)
            return OperationResult<IReadOnlyList<PickupReceiptView>>.Fail(AfterSalesErrorCodes.RequestNotFound, "Service request was not found.");
        return OperationResult<IReadOnlyList<PickupReceiptView>>.Ok(await views.PickupReceiptsAsync(request, forStaff: false, cancellationToken));
    }

    public async Task<OperationResult<PickupReceiptView>> GetForCustomerAsync(Guid customerUserId, Guid receiptId, CancellationToken cancellationToken)
        => await OwnedReceiptAsync(customerUserId, receiptId, cancellationToken) is null
            ? OperationResult<PickupReceiptView>.Fail(AfterSalesErrorCodes.PickupReceiptNotFound, "Pickup receipt was not found.")
            : await ReceiptViewAsync(receiptId, forStaff: false, cancellationToken);

    /// <summary>The customer acknowledges the handover of the listed devices (only their own PENDING_ACKNOWLEDGEMENT receipt): the devices are now off site.</summary>
    public async Task<OperationResult<PickupReceiptView>> AcknowledgeAsync(Guid customerUserId, Guid receiptId, string? note, CancellationToken cancellationToken)
    {
        if (await OwnedReceiptAsync(customerUserId, receiptId, cancellationToken) is null)
            return OperationResult<PickupReceiptView>.Fail(AfterSalesErrorCodes.PickupReceiptNotFound, "Pickup receipt was not found.");
        var result = await RunAsync(async token =>
        {
            var receipt = (await data.FindPickupReceiptAsync(receiptId, true, token))!;
            if (receipt.Status != PickupReceiptStatuses.PendingAcknowledgement) return Bad("This receipt is not waiting for your acknowledgment.");
            var request = (await data.FindRequestAsync(receipt.RequestId, true, token))!;
            var now = time.GetUtcNow();
            receipt.Status = PickupReceiptStatuses.Confirmed;
            receipt.CustomerAcknowledgedAt = now;
            receipt.CustomerAcknowledgementNote = Text.Trim(note, 500);
            receipt.UpdatedAt = now;
            receipt.Revision++;
            Touch(request, now);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "EQUIPMENT_PICKUP_ACKNOWLEDGED", customerUserId, receipt.ReceiptNumber, now);
            if ((await data.FindVisitAsync(receipt.VisitId, false, token))?.TechnicianUserId is { } technician)
                AfterSalesHistory.Notify(data, technician, "EQUIPMENT_PICKUP_ACKNOWLEDGED", $"{request.RequestNumber}: the customer acknowledged {receipt.ReceiptNumber}.", now, request.Id);
            AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Admin, token), "EQUIPMENT_OFF_SITE",
                $"{request.RequestNumber}: devices of {receipt.ReceiptNumber} are off site ({receipt.DestinationType} {receipt.DestinationName}).", now, request.Id);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return result.Succeeded ? await ReceiptViewAsync(receiptId, forStaff: false, cancellationToken) : result.As<PickupReceiptView>();
    }

    // ================================================================== manager / admin

    public async Task<OperationResult<IReadOnlyList<PickupReceiptView>>> ListForStaffAsync(Guid requestId, CancellationToken cancellationToken)
        => await data.FindRequestAsync(requestId, false, cancellationToken) is { } request
            ? OperationResult<IReadOnlyList<PickupReceiptView>>.Ok(await views.PickupReceiptsAsync(request, forStaff: true, cancellationToken))
            : OperationResult<IReadOnlyList<PickupReceiptView>>.Fail(AfterSalesErrorCodes.RequestNotFound, "Service request was not found.");

    /// <summary>Off-site tracking of a confirmed receipt with a device still off site: reference number and expected return (audited; pickup facts never change).</summary>
    public async Task<OperationResult<PickupReceiptView>> UpdateTrackingAsync(Guid managerUserId, Guid receiptId, OffSiteTrackingInput input, CancellationToken cancellationToken)
    {
        // Business V3: enforced in the handler, not only by the route (legacy routes and other callers cannot bypass it).
        if (await RoleProblemAsync(managerUserId, RoleCodes.Admin, cancellationToken) is { } forbidden) return forbidden.As<PickupReceiptView>();
        var reference = Text.Trim(input.ManufacturerReference, 100);
        var result = await RunAsync(async token =>
        {
            var receipt = await data.FindPickupReceiptAsync(receiptId, true, token);
            if (receipt is null) return NotFound(AfterSalesErrorCodes.PickupReceiptNotFound, "Pickup receipt was not found.");
            if (receipt.Revision != input.ExpectedRevision)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.StaleRevision, "The receipt changed meanwhile. Reload and try again.", new { currentRevision = receipt.Revision });
            if (receipt.Status != PickupReceiptStatuses.Confirmed
                || (await data.ListPickupItemsAsync([receipt.Id], false, token)).All(i => i.Status != PickupItemStatuses.UnderRepair))
                return Bad("Tracking is recorded while devices of an acknowledged receipt are off site.");
            if (input.ExpectedReturnAt is { } expected && expected <= receipt.PickedUpAt)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, "The expected return must be after the pickup.");
            var request = (await data.FindRequestAsync(receipt.RequestId, true, token))!;
            var now = time.GetUtcNow();
            receipt.ManufacturerReference = reference;
            receipt.ExpectedReturnAt = input.ExpectedReturnAt?.ToUniversalTime();
            receipt.UpdatedAt = now;
            receipt.Revision++;
            Touch(request, now);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "OFF_SITE_TRACKING_UPDATED", managerUserId,
                $"{receipt.ReceiptNumber}: reference {reference ?? "-"}, expected return {(receipt.ExpectedReturnAt is { } at ? DisplayTime.Format(at, calendar.TimeZone) : "-")}", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return result.Succeeded ? await ReceiptViewAsync(receiptId, forStaff: true, cancellationToken) : result.As<PickupReceiptView>();
    }

    /// <summary>
    /// Off-site result of a device of an acknowledged receipt (Manager).
    /// <list type="bullet">
    /// <item>REPAIRED: the device is back at the company (<c>receivedBackAt</c>, default now) and ready to return: the customer is notified and books the
    /// return appointment; the technician then verifies the original serial on site and reinstalls it (customer acceptance follows).</item>
    /// <item>NOT_REPAIRED: the repair failed, recorded with the manufacturer's / workshop's evidence and the original device's disposition. The backend then
    /// finalizes the free-replacement entitlement (2026-12-14, <see cref="OffSiteEntitlement"/>): ELIGIBLE → free replacement (the Manager registers the
    /// physical replacement device, no approval); NOT_ELIGIBLE → the unrepaired return (a new device is sold through Flow 2); missing facts → the technician
    /// supplies them. A failure never grants a replacement. Repeating NOT_REPAIRED changes nothing.</item>
    /// </list>
    /// Final once NOT_REPAIRED was recorded or a replacement approved; REPAIRED may be corrected until the return is verified.
    /// </summary>
    public async Task<OperationResult<PickupReceiptView>> RecordOutcomeAsync(Guid managerUserId, Guid pickupItemId, OffSiteOutcomeInput input, CancellationToken cancellationToken)
    {
        // Business V3: enforced in the handler, not only by the route (legacy routes and other callers cannot bypass it).
        if (await RoleProblemAsync(managerUserId, RoleCodes.Manager, cancellationToken) is { } forbidden) return forbidden.As<PickupReceiptView>();
        var outcome = input.RepairOutcome?.Trim().ToUpperInvariant();
        if (outcome is not (OffSiteRepairOutcomes.Repaired or OffSiteRepairOutcomes.NotRepaired))
            return Invalid<PickupReceiptView>("repairOutcome",
                $"One of {OffSiteRepairOutcomes.Repaired}, {OffSiteRepairOutcomes.NotRepaired}; a manufacturer replacement is approved through its own endpoint.");
        var disposition = Text.Trim(input.OriginalDisposition, 500);
        if (outcome == OffSiteRepairOutcomes.NotRepaired)
        {
            if (input.EvidenceFileId is not { } evidenceFile)
                return OperationResult<PickupReceiptView>.Fail(AfterSalesErrorCodes.EvidenceRequired,
                    "Attach the manufacturer's or workshop's evidence that the repair failed.");
            if (disposition is null)
                return Invalid<PickupReceiptView>("originalDisposition", "Record what happens to the original device (e.g. retained by the manufacturer under RMA …).");
            // A repeat of the same decision is answered with the current state before the evidence is checked (the first call already used it).
            if (await data.FindPickupItemAsync(pickupItemId, false, cancellationToken) is { RepairOutcome: OffSiteRepairOutcomes.NotRepaired } already)
                return await ReceiptViewAsync(already.ReceiptId, forStaff: true, cancellationToken);
            if (await EvidenceProblemAsync([evidenceFile], managerUserId, cancellationToken) is { } evidenceProblem) return evidenceProblem.As<PickupReceiptView>();
        }
        Guid receiptId = Guid.Empty;
        var result = await RunAsync(async token =>
        {
            var (item, receipt, request, problem) = await OffSiteItemAsync(pickupItemId, token);
            if (problem is not null) return problem;
            receiptId = receipt!.Id;
            if (item!.ReplacementSerialNumber is not null) return Bad("A manufacturer replacement was approved for this device; its outcome is final.");
            if (item.RepairOutcome == OffSiteRepairOutcomes.NotRepaired)
                return outcome == OffSiteRepairOutcomes.NotRepaired ? OperationResult<bool>.Fail(Noop, "already recorded")
                    : Bad("The repair was recorded as failed and is final: the replacement path follows the contractual entitlement (free replacement device, or the "
                          + "unrepaired return; a new device is sold through Flow 2).");
            var now = time.GetUtcNow();
            DateTimeOffset? back = input.ReceivedBackAt?.ToUniversalTime() ?? (outcome == OffSiteRepairOutcomes.Repaired ? now : null);
            if (back is { } b && (b > now || b < receipt.PickedUpAt))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, "The return date must be between the pickup and now.");
            item.RepairOutcome = outcome;
            item.ReceivedBackAt = back;
            item.ProgressNote = Text.Trim(input.Note, 1000);
            item.UpdatedAt = now;
            receipt.UpdatedAt = now;
            receipt.Revision++;
            Touch(request!, now);
            if (outcome == OffSiteRepairOutcomes.Repaired)
            {
                // The repaired original is at the company: the customer books the return (never scheduled automatically).
                item.ReturnReadyAt ??= now;
                AfterSalesHistory.Record(data, EventSubjects.Request, request!.Id, "OFF_SITE_OUTCOME_RECORDED", managerUserId,
                    $"{receipt.ReceiptNumber}: {item.OriginalSerialNumber} {outcome}{(item.ProgressNote is { } note ? $"; {note}" : "")}", now);
                AfterSalesHistory.Notify(data, request.CustomerUserId, ReturnReadyNotification,
                    $"{request.RequestNumber}: thiết bị {item.OriginalSerialNumber} đã sửa xong và sẵn sàng lắp lại; vui lòng đặt lịch hẹn trả thiết bị.", now, request.Id);
                return OperationResult<bool>.Ok(true);
            }
            // A failed repair is not ready to return as repaired: an earlier REPAIRED readiness / booking no longer applies.
            item.ReturnReadyAt = null;
            item.ReturnBookedAt = null;
            item.ReturnBookingId = null;
            item.ReturnPreferredStartsAt = null;
            var failedItem = (await data.ListItemsAsync(request!.Id, true, token)).FirstOrDefault(i => i.Id == item.ServiceItemId);
            var coverage = failedItem?.Coverage ?? ItemCoverages.Pending;
            // A PAID repair that failed: recorded as such (who, when, which item and payment) — nothing is refunded, kept or credited by the application
            // (SmartSolar does not support refunds, 2026-12-12); any financial settlement with the customer happens outside the system. Payments stay PAID.
            if (failedItem?.QuotationId is { } paidQuotationId && await data.FindQuotationAsync(paidQuotationId, false, token) is { Status: QuotationStatuses.Paid } paid)
            {
                item.FinancialResolutionStatus = FinancialResolutionStatuses.UnresolvedPaidRepair;
                AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "PAID_REPAIR_NOT_COMPLETED", managerUserId,
                    $"item {failedItem.Id}: quotation {paid.Id} ({paid.CustomerAmount:0} VND) was paid and the repair failed; no refund in the application, "
                    + "any financial settlement is handled outside the system", now);
                AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Admin, token), "PAID_REPAIR_NOT_COMPLETED",
                    $"{request.RequestNumber}: a paid repair could not be completed; any financial arrangement is handled outside the system.", now, request.Id);
            }
            var evidence = Evidence(request.Id, null, input.EvidenceFileId!.Value, $"repair failed {receipt.ReceiptNumber}: {item.OriginalSerialNumber}", managerUserId, now);
            item.OutcomeEvidenceId = evidence.Id;
            item.OriginalDisposition = disposition;
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "OFF_SITE_REPAIR_FAILED", managerUserId,
                $"{receipt.ReceiptNumber}: {item.OriginalSerialNumber} not repaired ({disposition}); item coverage {coverage}", now);
            AfterSalesHistory.Record(data, EventSubjects.Asset, item.AssetId, "REPAIR_FAILED", managerUserId, $"{receipt.ReceiptNumber}: {disposition}", now);
            // 2026-12-14: the backend decides the replacement path from the entitlement evaluated on the contractual snapshot at the INCIDENT date (never the
            // factory's completion date) and finalizes it now: ELIGIBLE → free replacement (no Manager approval), NOT_ELIGIBLE → final (the failure never grants
            // it), missing facts → the technician supplies them (nothing granted or charged meanwhile).
            if (failedItem is not null)
                await OffSiteEntitlement.ResolveFailedRepairAsync(data, diagnosis, request, failedItem, item, managerUserId, now, token);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        if (result.ErrorCode == Noop) return await ReceiptViewAsync(receiptId, forStaff: true, cancellationToken);
        return result.Succeeded ? await ReceiptViewAsync(receiptId, forStaff: true, cancellationToken) : result.As<PickupReceiptView>();
    }

    /// <summary>
    /// Registers the actual replacement device of an off-site device (Manager: physical equipment management, 2026-12-14 — no approval decision): manufacturer,
    /// model, serial, specifications and the manufacturer's / stock evidence (a verified SERVICE_EVIDENCE file uploaded by the Manager) are required; the reason
    /// is optional. FREE (WARRANTY funding) only when the backend finalized the free-replacement entitlement as ELIGIBLE at the failed repair (incident date,
    /// contractual snapshot, technician's facts) — never from the coverage, the remedy scope or the failure alone; otherwise only a replacement item quoted,
    /// agreed and PAID in the previous flow (PURCHASED). The serial must differ from the original, be unregistered and not approved for another device. Final
    /// for the device; the original asset is never changed. When the device is at SmartSolar the customer is invited to book the replacement installation; the
    /// technician then verifies exactly this serial on site and registers it.
    /// </summary>
    public async Task<OperationResult<PickupReceiptView>> ApproveReplacementAsync(Guid managerUserId, Guid pickupItemId, ReplacementApprovalInput input,
        CancellationToken cancellationToken)
    {
        // Business V3: enforced in the handler, not only by the route (legacy routes and other callers cannot bypass it).
        if (await RoleProblemAsync(managerUserId, RoleCodes.Manager, cancellationToken) is { } forbidden) return forbidden.As<PickupReceiptView>();
        var manufacturer = Text.Trim(input.Manufacturer, 100)?.ToUpperInvariant();
        var model = Text.Trim(input.Model, 100);
        var serial = Text.Trim(input.SerialNumber, 100)?.ToUpperInvariant();
        var specifications = Text.Trim(input.Specifications, 500);
        var reason = Text.Trim(input.Reason, 500);
        var errors = new Dictionary<string, string[]>();
        // 2026-12-14: the device is a catalog product (productId); manufacturer and model then come from the catalog (typed values must match it).
        // Manufacturer / model are the catalog product's (free replacement: the original device's product). Typed values are only cross-checked; they are
        // required only for a previous-flow paid replacement without a product (checked below).

        if (serial is null) errors["serialNumber"] = ["Required (at most 100 characters)."];
        if (specifications is null) errors["specifications"] = ["Required: the essential technical specification of the replacement (at most 500 characters)."];
        if (errors.Count > 0) return Invalid<PickupReceiptView>(errors);
        if (input.EvidenceFileId is not { } evidenceFile)
            return OperationResult<PickupReceiptView>.Fail(AfterSalesErrorCodes.EvidenceRequired, "Attach the manufacturer's supporting evidence (replacement note, RMA document…).");
        if (await EvidenceProblemAsync([evidenceFile], managerUserId, cancellationToken) is { } evidenceProblem) return evidenceProblem.As<PickupReceiptView>();

        Guid receiptId = Guid.Empty;
        var result = await RunAsync(async token =>
        {
            var (item, receipt, request, problem) = await OffSiteItemAsync(pickupItemId, token);
            if (problem is not null) return problem;
            receiptId = receipt!.Id;
            if (item!.ReplacementSerialNumber is not null) return Bad("A replacement is already approved for this device.");
            if (item.UnrepairedReturnAuthorizedAt is not null) return Bad("The unrepaired return of this device was already authorized.");
            // 2026-12-14: the Manager registers the physical device; the entitlement is the backend's. FREE (WARRANTY) only when the system set the WARRANTY
            // funding from the entitlement finalized at the failed repair (resolved now, by the same rules, for a failure recorded before this change);
            // otherwise only a replacement item quoted, agreed and PAID in the previous flow (no invented price). The paid purchase takes precedence.
            var serviceItems = await data.ListItemsAsync(request!.Id, true, token);
            var original = serviceItems.FirstOrDefault(i => i.Id == item.ServiceItemId);
            var purchase = item.ReplacementServiceItemId is { } purchaseId ? serviceItems.FirstOrDefault(i => i.Id == purchaseId) : null;
            var paidPurchase = purchase?.Status is ItemStatuses.Authorized or ItemStatuses.Done;
            var now0 = time.GetUtcNow();
            if (!paidPurchase && item.ReplacementFunding is null && original is not null && item.RepairOutcome == OffSiteRepairOutcomes.NotRepaired)
                await OffSiteEntitlement.ResolveFailedRepairAsync(data, diagnosis, request, original, item, null, now0, token);
            var entitled = !paidPurchase && item.ReplacementFunding == ReplacementFundings.Warranty;
            if (!entitled && !paidPurchase)
            {
                var stored = original is null ? null : WarrantyDiagnosisService.StoredReplacement(original);
                return OperationResult<bool>.Fail(Warranty.WarrantyErrorCodes.ReplacementNotEligible,
                    item.RepairOutcome != OffSiteRepairOutcomes.NotRepaired
                        ? "Record the failed repair first (NOT_REPAIRED): the free-replacement entitlement is decided from it."
                        : "The device is not entitled to a free replacement under its contract (decided by the backend, not by approval): authorize the unrepaired return; "
                          + "a new device is sold through Flow 2 at the return visit. Missing data (evidence, warranty start) is supplied, then re-evaluated.",
                    new
                    {
                        replacementEligibility = stored?.Result ?? original?.ReplacementEligibilityResult ?? "NOT_EVALUATED",
                        basis = stored?.Basis,
                        reasonCodes = stored?.ReasonCodes ?? [],
                        missingConditions = stored?.MissingConditions ?? [],
                    });
            }
            reason ??= entitled ? "Đổi mới miễn phí theo hợp đồng (quyền đổi mới được hệ thống xác định khi sửa chữa không thành công)." : "Thiết bị thay thế đã được báo giá và thanh toán.";
            // Equipment validation (2026-12-14): a free replacement is always a catalog product of the same equipment type; a paid one from the previous flow is
            // validated the same way when its product is given. Manufacturer and model are the catalog product's.
            var originalAsset = (await data.FindAssetAsync(item.AssetId, false, token))!;
            ReplacementProduct? product = null;
            if (!entitled && input.ProductId is null && (manufacturer is null || model is null))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, "Give the replacement's productId (or manufacturer and model).");
            if (entitled || input.ProductId is not null)
            {
                var (validated, incompatible) = await ReplacementEquipment.ValidateAsync(data, originalAsset, input.ProductId, manufacturer, model, entitled, token);
                if (incompatible is not null) return incompatible;
                product = validated!;
                manufacturer = product.Manufacturer.ToUpperInvariant();
                model = product.Model;
            }
            item.ReplacementFunding = entitled ? ReplacementFundings.Warranty : ReplacementFundings.Purchased;
            item.ReplacementProductId = product?.ProductId;
            if (manufacturer == item.OriginalManufacturer.ToUpperInvariant() && SameSerial(serial!, item.OriginalSerialNumber))
                return Bad("The replacement serial is the original device's serial: record the outcome REPAIRED instead.");
            if (await data.SerialExistsAsync(manufacturer!, serial!, null, token) || await data.IsReplacementSerialApprovedAsync(manufacturer!, serial!, token))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.DuplicateSerial, $"Serial {serial} of {manufacturer} is already registered or approved for another device.");
            var now = time.GetUtcNow();
            var evidence = Evidence(request!.Id, null, evidenceFile, $"manufacturer replacement {receipt.ReceiptNumber}: {item.OriginalSerialNumber} → {serial}", managerUserId, now);
            item.ReplacementManufacturer = manufacturer;
            item.ReplacementModel = model;
            item.ReplacementSerialNumber = serial;
            item.ReplacementSpecifications = specifications;
            item.ReplacementReason = reason;
            item.ReplacementEvidenceId = evidence.Id;
            item.ReplacementApprovedByUserId = managerUserId;
            item.ReplacementApprovedAt = now;
            item.RepairOutcome = OffSiteRepairOutcomes.ReplacedByManufacturer;
            item.ReceivedBackAt ??= now;
            var ready = input.ReadyForReturn ?? true;
            // The return readiness follows the replacement device now (an earlier REPAIRED readiness / booking of the original no longer applies).
            item.ReturnReadyAt = ready ? now : null;
            if (!ready)
            {
                item.ReturnBookedAt = null;
                item.ReturnBookingId = null;
                item.ReturnPreferredStartsAt = null;
            }
            item.UpdatedAt = now;
            receipt.UpdatedAt = now;
            receipt.Revision++;
            Touch(request, now);
            AfterSalesHistory.Record(data, EventSubjects.Asset, item.AssetId, "MANUFACTURER_REPLACEMENT_APPROVED", managerUserId,
                $"{item.OriginalSerialNumber} → {serial} ({manufacturer} {model}"
                + (product is null ? ")" : $", catalog {product.Sku}{(product.SameProductAsOriginal ? ", same product" : ", DIFFERENT product of the same type")})")
                + $"; {reason}", now);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "MANUFACTURER_REPLACEMENT_APPROVED", managerUserId,
                $"{receipt.ReceiptNumber}: {item.OriginalSerialNumber} → {serial}; {item.ReplacementFunding}"
                + (entitled ? " (free replacement, entitlement decided by the backend)" : " (paid replacement item)") + $"; {reason}", now);
            // Code kept for backward compatibility; the text states a registered replacement device (no approval).
            AfterSalesHistory.Notify(data, request.CustomerUserId, "EQUIPMENT_REPLACEMENT_APPROVED",
                $"{request.RequestNumber}: thiết bị thay thế {serial} đã được ghi nhận cho thiết bị {item.OriginalSerialNumber}"
                + (ready ? "; vui lòng đặt lịch hẹn lắp đặt thiết bị thay thế." : "; SmartSolar sẽ báo khi thiết bị sẵn sàng để lắp đặt."), now, request.Id);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return result.Succeeded ? await ReceiptViewAsync(receiptId, forStaff: true, cancellationToken) : result.As<PickupReceiptView>();
    }

    // ================================================================== equipment identity on site (2026-12-08)

    /// <summary>
    /// Identifies one actual device of a count-based lot of the request's installation during the technician's own started visit (any purpose): its real
    /// serial and two verified photos (device, serial label). The lot keeps the other units (100 → 99 + 1 identified: the installed quantity never changes;
    /// the last unit is identified in place). The unit keeps the lot's product, warranty, position and registration; per-panel coverage units move with it
    /// (the same physical panel stays covered). Atomic and safe under concurrency (conditional updates on the lot); the serial is unique per manufacturer.
    /// </summary>
    public async Task<OperationResult<IdentifiedDeviceView>> IdentifyDeviceAsync(Guid technicianUserId, Guid visitId, DeviceIdentificationInput input,
        CancellationToken cancellationToken)
    {
        var serial = Text.Trim(input.SerialNumber, 100)?.ToUpperInvariant();
        if (serial is null) return Invalid<IdentifiedDeviceView>("serialNumber", "Type the serial number read on the device (at most 100 characters).");
        if (input.DevicePhotoFileId is not { } photo || input.SerialLabelPhotoFileId is not { } label)
            return OperationResult<IdentifiedDeviceView>.Fail(AfterSalesErrorCodes.EvidenceRequired, "Add a photo of the device and a photo of its serial label.");
        if (photo == label) return Invalid<IdentifiedDeviceView>("serialLabelPhotoFileId", "Use two different photos.");
        if (await EvidenceProblemAsync([photo, label], technicianUserId, cancellationToken) is { } evidenceProblem) return evidenceProblem.As<IdentifiedDeviceView>();

        Guid deviceId = Guid.Empty;
        var lotLeft = false;
        var result = await RunAsync(async token =>
        {
            var visit = await data.FindVisitAsync(visitId, false, token);
            if (visit is null || visit.TechnicianUserId != technicianUserId) return NotFound(AfterSalesErrorCodes.VisitNotFound, "Visit was not found.");
            await data.LockTechniciansAsync([technicianUserId], token);
            var assignment = await data.FindCurrentAssignmentAsync(visitId, false, token);
            if (assignment?.Status != AssignmentStatuses.Accepted || visit.Status != VisitStatuses.InProgress)
                return Bad("Devices are identified on site, during your started visit.");
            var request = (await data.FindRequestAsync(visit.RequestId, true, token))!;
            var lot = await data.FindAssetAsync(input.LotAssetId, false, token);
            if (lot is null || lot.ProjectId != request.ProjectId || lot.SerialNumber is not null || lot.Status != InstalledAssetStatuses.Active)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.LotIdentificationInvalid,
                    "Choose an active count-based row (no serial) of this installation; a registered serial device needs no identification.");
            if (await data.SerialExistsAsync(lot.Manufacturer, serial, null, token) || await data.IsReplacementSerialApprovedAsync(lot.Manufacturer, serial, token))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.DuplicateSerial, $"Serial {serial} of {lot.Manufacturer} is already registered.");
            var now = time.GetUtcNow();
            if (lot.Quantity == 1)
            {
                // The last unidentified unit: it simply receives its real serial (never another one: the update requires the row to have none).
                if (await data.IdentifySingleUnitLotAsync(lot.Id, serial, token) != 1) return Stale();
                deviceId = lot.Id;
            }
            else
            {
                if (await data.TakeUnitFromLotAsync(lot.Id, lot.Quantity, token) != 1) return Stale();
                var device = new InstalledAsset
                {
                    Id = Guid.NewGuid(), ProjectId = lot.ProjectId, AssetType = lot.AssetType, ProductId = lot.ProductId, Manufacturer = lot.Manufacturer, Model = lot.Model,
                    SerialNumber = serial, Quantity = 1, PositionCode = lot.PositionCode, WarrantyMonths = lot.WarrantyMonths, WarrantySource = lot.WarrantySource,
                    WarrantyStartsAt = lot.WarrantyStartsAt, WarrantyEndsAt = lot.WarrantyEndsAt, RegisteredByUserId = lot.RegisteredByUserId, RegisteredAt = lot.RegisteredAt,
                    Status = InstalledAssetStatuses.Active, Specifications = lot.Specifications, ContractWarrantyItemId = lot.ContractWarrantyItemId,
                };
                data.Add(device);
                deviceId = device.Id;
                lotLeft = true;
                // Coverage units that no longer fit the smaller lot follow the identified panel (same term, same physical unit; nothing gained or lost).
                var remaining = lot.Quantity - 1;
                var allocations = await data.ListCoverageAllocationsForAssetAsync(lot.Id, true, token);
                if (allocations.Count > 0) await data.LockContractAsync(allocations[0].ContractId, token);
                foreach (var allocation in allocations.Where(a => a.UnitCount > remaining))
                {
                    allocation.UnitCount -= 1;
                    data.Add(new ServiceCoverageAllocation
                    {
                        Id = Guid.NewGuid(), SubscriptionId = allocation.SubscriptionId, ContractId = allocation.ContractId, InstalledAssetId = device.Id,
                        Kind = allocation.Kind, UnitCount = 1, CreatedAt = now, CoveredSerialNumber = device.SerialNumber,
                    });
                }
            }
            Evidence(request.Id, visit.Id, photo, $"identified device {serial}", technicianUserId, now);
            Evidence(request.Id, visit.Id, label, $"identified device {serial}: serial label", technicianUserId, now);
            Touch(request, now);
            AfterSalesHistory.Record(data, EventSubjects.Asset, lot.Id, "DEVICE_IDENTIFIED_FROM_LOT", technicianUserId,
                $"{serial} identified from the lot of {lot.Quantity} ({lot.Manufacturer} {lot.Model}) as asset {deviceId} ({request.RequestNumber})", now);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "DEVICE_IDENTIFIED_FROM_LOT", technicianUserId, $"{serial} (asset {deviceId})", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        if (!result.Succeeded) return result.As<IdentifiedDeviceView>();
        var identified = (await data.FindAssetAsync(deviceId, false, cancellationToken))!;
        var rest = lotLeft ? await data.FindAssetAsync(input.LotAssetId, false, cancellationToken) : null;
        return OperationResult<IdentifiedDeviceView>.Ok(new IdentifiedDeviceView(AfterSalesViews.Asset(identified), rest is null ? null : AfterSalesViews.Asset(rest)));
    }

    /// <summary>
    /// Compares the serial read on a device with the visit's installation (technician's own visit). A MATCH returns the registered device; a serial of another
    /// installation or an unregistered serial is a discrepancy written to the request history (nothing is changed or associated; no other customer's data
    /// is returned). Routine maintenance does not need it: the visit view already lists every registered device.
    /// </summary>
    public async Task<OperationResult<SerialCheckView>> CheckSerialAsync(Guid technicianUserId, Guid visitId, SerialCheckInput input, CancellationToken cancellationToken)
    {
        var serial = Text.Trim(input.SerialNumber, 100)?.ToUpperInvariant();
        if (serial is null) return Invalid<SerialCheckView>("serialNumber", "Type the serial number read on the device (at most 100 characters).");
        var visit = await data.FindVisitAsync(visitId, false, cancellationToken);
        if (visit is null || visit.TechnicianUserId != technicianUserId || visit.Status is VisitStatuses.Cancelled or VisitStatuses.Declined)
            return OperationResult<SerialCheckView>.Fail(AfterSalesErrorCodes.VisitNotFound, "Visit was not found.");
        var request = (await data.FindRequestAsync(visit.RequestId, false, cancellationToken))!;
        var found = await data.FindAssetsBySerialAsync(serial, Text.Trim(input.Manufacturer, 100), cancellationToken);
        if (found.FirstOrDefault(a => a.ProjectId == request.ProjectId) is { } mine)
            return OperationResult<SerialCheckView>.Ok(new SerialCheckView(SerialCheckResults.Match, serial,
                (await views.AssetsWithOffSiteAsync([mine], cancellationToken)).Single()));
        var verdict = found.Count > 0 ? SerialCheckResults.OtherInstallation : SerialCheckResults.NotRegistered;
        await data.ExecuteInTransactionAsync<bool>(async token =>
        {
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "SERIAL_CHECK_MISMATCH", technicianUserId, $"{serial}: {verdict} (visit {visit.Id})", time.GetUtcNow());
            await data.SaveChangesAsync(token);
            return (true, true);
        }, cancellationToken);
        return OperationResult<SerialCheckView>.Ok(new SerialCheckView(verdict, serial, null));
    }

    private static OperationResult<bool> Stale()
        => OperationResult<bool>.Fail(AfterSalesErrorCodes.StaleRevision, "The lot changed meanwhile. Reload and try again.");

    // ================================================================== helpers

    /// <summary>Serials compare without surrounding spaces and case (installation stores them upper-cased; older replacements may not be).</summary>
    public static bool SameSerial(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    public static string NewReceiptNumber(DateTimeOffset now)
        => $"EP-{now:yyyyMMdd}-{Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3))}";

    private async Task<OperationResult<bool>?> EvidenceProblemAsync(IReadOnlyCollection<Guid> fileIds, Guid uploaderUserId, CancellationToken cancellationToken)
    {
        var verified = await files.RequireVerifiedAsync(fileIds, FilePurposes.ServiceEvidence, uploaderUserId, cancellationToken);
        if (!verified.Succeeded) return verified.As<bool>();
        foreach (var id in fileIds)
            if (await data.IsEvidenceFileUsedAsync(id, cancellationToken))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, "This photo is already attached.");
        return null;
    }

    private ServiceEvidence Evidence(Guid requestId, Guid? visitId, Guid fileId, string caption, Guid actorUserId, DateTimeOffset now)
    {
        var evidence = new ServiceEvidence
        {
            Id = Guid.NewGuid(), RequestId = requestId, VisitId = visitId, FileId = fileId, Caption = Text.Trim(caption, 300), AddedByUserId = actorUserId, AddedAt = now,
        };
        data.Add(evidence);
        return evidence;
    }

    /// <summary>The technician's own accepted IN_PROGRESS repair / rework visit with its tracked request (or the refusal).</summary>
    private async Task<(ServiceVisit? Visit, ServiceRequest? Request, OperationResult<bool>? Problem)> OpenVisitAsync(Guid technicianUserId, Guid visitId, CancellationToken token)
    {
        var visit = await data.FindVisitAsync(visitId, false, token);
        if (visit is null || visit.TechnicianUserId != technicianUserId) return (null, null, NotFound(AfterSalesErrorCodes.VisitNotFound, "Visit was not found."));
        await data.LockTechniciansAsync([technicianUserId], token);
        var assignment = await data.FindCurrentAssignmentAsync(visitId, false, token);
        if (assignment?.Status != AssignmentStatuses.Accepted || visit.Status != VisitStatuses.InProgress || visit.Purpose is not (VisitPurposes.Repair or VisitPurposes.Rework))
            return (null, null, Bad("Devices are picked up and reinstalled during your started repair visit."));
        return (visit, (await data.FindRequestAsync(visit.RequestId, true, token))!, null);
    }

    /// <summary>An UNDER_REPAIR item of an acknowledged receipt, with its tracked receipt and request.</summary>
    private async Task<(EquipmentPickupItem?, EquipmentPickupReceipt?, ServiceRequest?, OperationResult<bool>?)> OffSiteItemAsync(Guid pickupItemId, CancellationToken token)
    {
        var item = await data.FindPickupItemAsync(pickupItemId, true, token);
        if (item is null) return (null, null, null, NotFound(AfterSalesErrorCodes.PickupItemNotFound, "Pickup item was not found."));
        var receipt = (await data.FindPickupReceiptAsync(item.ReceiptId, true, token))!;
        if (receipt.Status != PickupReceiptStatuses.Confirmed || item.Status != PickupItemStatuses.UnderRepair)
            return (null, null, null, Bad("The device is not off site (pickup not acknowledged, cancelled, or already returned)."));
        return (item, receipt, (await data.FindRequestAsync(receipt.RequestId, true, token))!, null);
    }

    private async Task<EquipmentPickupReceipt?> OwnedReceiptAsync(Guid customerUserId, Guid receiptId, CancellationToken cancellationToken)
    {
        var receipt = await data.FindPickupReceiptAsync(receiptId, false, cancellationToken);
        if (receipt is null) return null;
        var request = await data.FindRequestAsync(receipt.RequestId, false, cancellationToken);
        return request?.CustomerUserId == customerUserId ? receipt : null;
    }

    private async Task<OperationResult<PickupReceiptView>> ReceiptViewAsync(Guid receiptId, bool forStaff, CancellationToken cancellationToken)
    {
        var receipt = (await data.FindPickupReceiptAsync(receiptId, false, cancellationToken))!;
        var request = (await data.FindRequestAsync(receipt.RequestId, false, cancellationToken))!;
        return OperationResult<PickupReceiptView>.Ok((await views.PickupReceiptsAsync(request, forStaff, cancellationToken)).Single(r => r.ReceiptId == receiptId));
    }

    /// <summary>The request row's revision is the concurrency token every off-site change goes through (with the receipt's own revision).</summary>
    /// <summary>Business V3 role ownership: null when the actor is an active holder of <paramref name="role"/>.</summary>
    private async Task<OperationResult<bool>?> RoleProblemAsync(Guid userId, string role, CancellationToken token)
        => await data.IsActiveUserWithRoleAsync(userId, role, token) ? null
            : OperationResult<bool>.Fail(AfterSalesErrorCodes.RoleNotAuthorized, $"Only an active {role} can perform this step.");

    // ================================================================== failed off-site repair resolution (Business V3)

    /// <summary>Whether the item's contractual remedy includes a replacement (legacy items: the existing warranty rule applies).</summary>
    /// <summary>
    /// Retired (2026-12-13): a replacement the customer buys is a NEW installation contract opened from the return visit
    /// (<see cref="StartReplacementPurchaseAsync"/> → Flow 2 with its own 30/70 plan), never a chargeable after-sales item, so the same device is never sold
    /// through two competing workflows. Proposals created before stay valid: their quotation, payment and the PURCHASED approval
    /// (<see cref="ApproveReplacementAsync"/>) are unchanged, and a paid one is completed there.
    /// </summary>
    public Task<OperationResult<PickupReceiptView>> ProposeChargeableReplacementAsync(Guid managerUserId, Guid pickupItemId, string? reason, CancellationToken cancellationToken)
        => Task.FromResult(OperationResult<PickupReceiptView>.Fail(AfterSalesErrorCodes.ChargeableReplacementRetired,
            "A replacement the customer buys is a new contract: during the return visit the technician opens it with "
            + "POST /api/technicians/me/after-sales/visits/{visitId}/pickup-items/{pickupItemId}/replacement-purchase."));

    /// <summary>
    /// Manager: the device could not be repaired, is not replaced free of charge and the customer does not buy a replacement — authorizes returning the original
    /// device unrepaired (reason mandatory). Refused while a replacement item is already paid (that money is an open decision, not silently dropped). An open
    /// replacement proposal is declined. The device is then ready to return: the customer books the return appointment, the technician hands it back and verifies
    /// the original serial with photos (it is never reinstalled as working), and the customer confirms receipt. The outcome stays NOT_REPAIRED; the device is
    /// recorded as non-operational. No refund is created.
    /// </summary>
    public async Task<OperationResult<PickupReceiptView>> AuthorizeUnrepairedReturnAsync(Guid managerUserId, Guid pickupItemId, string? reason, CancellationToken cancellationToken)
    {
        if (await RoleProblemAsync(managerUserId, RoleCodes.Manager, cancellationToken) is { } forbidden) return forbidden.As<PickupReceiptView>();
        var text = Text.Trim(reason, 1000);
        if (text is null) return OperationResult<PickupReceiptView>.Fail(AfterSalesErrorCodes.ReasonRequired, "Record the customer's refusal and the reason.");
        Guid receiptId = Guid.Empty;
        var result = await RunAsync(async token =>
        {
            var (item, receipt, request, problem) = await OffSiteItemAsync(pickupItemId, token);
            if (problem is not null) return problem;
            receiptId = receipt!.Id;
            if (item!.RepairOutcome != OffSiteRepairOutcomes.NotRepaired || item.ReplacementSerialNumber is not null)
                return Bad("Only a failed repair without a registered replacement device can be returned unrepaired.");
            if (item.UnrepairedReturnAuthorizedAt is not null) return OperationResult<bool>.Fail(Noop, "already authorized");
            var now = time.GetUtcNow();
            if (item.ReplacementServiceItemId is { } proposalId)
            {
                var proposal = (await data.ListItemsAsync(request!.Id, true, token)).First(i => i.Id == proposalId);
                if (proposal.Status is ItemStatuses.Authorized or ItemStatuses.Done)
                    return OperationResult<bool>.Fail(AfterSalesErrorCodes.PaidCancellationUnsupported,
                        "The replacement was already agreed and paid: refusing it now would owe the customer money, which is an open business decision.");
                if (proposal.QuotationId is { } q && await data.FindQuotationAsync(q, true, token) is { } quotation && QuotationStatuses.IsOpen(quotation.Status))
                    await AfterSalesWorkflow.CloseQuotationAsync(data, quotation, QuotationStatuses.Rejected, ItemStatuses.Declined, managerUserId, now, token);
                proposal.Status = ItemStatuses.Declined;
                proposal.UpdatedAt = now;
            }
            item.UnrepairedReturnAuthorizedAt = now;
            item.UnrepairedReturnAuthorizedByUserId = managerUserId;
            item.UnrepairedReturnReason = text;
            // Authorizing the return means the original device is at SmartSolar and can be booked for its return.
            item.ReceivedBackAt ??= now;
            item.ReturnReadyAt ??= now;
            item.UpdatedAt = now;
            receipt.UpdatedAt = now;
            receipt.Revision++;
            // A declined replacement proposal no longer holds the request in decision / quotation: the return is the remaining work.
            if (request!.Status is ServiceRequestStatuses.AwaitingDecision or ServiceRequestStatuses.AwaitingQuotation or ServiceRequestStatuses.AwaitingCustomer)
                AfterSalesWorkflow.Move(data, request, AfterSalesWorkflow.NextStatus(await data.ListItemsAsync(request.Id, true, token)), managerUserId,
                    "replacement declined: unrepaired return authorized", now);
            else Touch(request, now);
            AfterSalesHistory.Record(data, EventSubjects.Request, request!.Id, "UNREPAIRED_RETURN_AUTHORIZED", managerUserId, $"{receipt.ReceiptNumber}: {item.OriginalSerialNumber}; {text}", now);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "UNREPAIRED_RETURN_AUTHORIZED",
                $"{request.RequestNumber}: thiết bị {item.OriginalSerialNumber} không sửa được và sẽ được trả lại nguyên trạng; vui lòng đặt lịch hẹn nhận lại thiết bị.",
                now, request.Id);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        if (result.ErrorCode == Noop) return await ReceiptViewAsync(receiptId, forStaff: true, cancellationToken);
        return result.Succeeded ? await ReceiptViewAsync(receiptId, forStaff: true, cancellationToken) : result.As<PickupReceiptView>();
    }

    /// <summary>
    /// Manager: the device to return (repaired original, approved replacement or unrepaired original) is now physically at SmartSolar. Needs a decided outcome
    /// (REPAIRED, an approved replacement, or an authorized unrepaired return). The customer is notified and books the return; nothing is scheduled automatically.
    /// </summary>
    public async Task<OperationResult<PickupReceiptView>> MarkReadyForReturnAsync(Guid managerUserId, Guid pickupItemId, CancellationToken cancellationToken)
    {
        if (await RoleProblemAsync(managerUserId, RoleCodes.Manager, cancellationToken) is { } forbidden) return forbidden.As<PickupReceiptView>();
        Guid receiptId = Guid.Empty;
        var result = await RunAsync(async token =>
        {
            var (item, receipt, request, problem) = await OffSiteItemAsync(pickupItemId, token);
            if (problem is not null) return problem;
            receiptId = receipt!.Id;
            var decided = item!.RepairOutcome is OffSiteRepairOutcomes.Repaired or OffSiteRepairOutcomes.ReplacedByManufacturer
                          || item.RepairOutcome == OffSiteRepairOutcomes.NotRepaired && item.UnrepairedReturnAuthorizedAt is not null;
            if (!decided) return Bad("Record the repair outcome, register the replacement device (free replacement) or authorize the unrepaired return first.");
            if (item.ReturnReadyAt is not null) return OperationResult<bool>.Fail(Noop, "already ready");
            var now = time.GetUtcNow();
            item.ReturnReadyAt = now;
            item.ReceivedBackAt ??= now;
            item.UpdatedAt = now;
            receipt.UpdatedAt = now;
            receipt.Revision++;
            Touch(request!, now);
            var device = item.ReplacementSerialNumber ?? item.OriginalSerialNumber;
            AfterSalesHistory.Record(data, EventSubjects.Request, request!.Id, "EQUIPMENT_READY_FOR_RETURN", managerUserId, $"{receipt.ReceiptNumber}: {device} ({item.RepairOutcome})", now);
            AfterSalesHistory.Notify(data, request.CustomerUserId, ReturnReadyNotification,
                item.RepairOutcome == OffSiteRepairOutcomes.ReplacedByManufacturer
                    ? $"{request.RequestNumber}: thiết bị thay thế {device} đã sẵn sàng; vui lòng đặt lịch hẹn lắp đặt thiết bị thay thế."
                    : $"{request.RequestNumber}: thiết bị {device} đã sẵn sàng; vui lòng đặt lịch hẹn trả / lắp đặt thiết bị.", now, request.Id);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        if (result.ErrorCode == Noop || result.Succeeded) return await ReceiptViewAsync(receiptId, forStaff: true, cancellationToken);
        return result.As<PickupReceiptView>();
    }

    /// <summary>
    /// Customer: books ONE return appointment (preferred time, in the future) for one or more devices of the request that are ready to return — repaired,
    /// replaced or unrepaired, from one or several receipts. Reuses the request (no new service request): the devices share a booking id, the request's
    /// preferred time is set and the dispatchers (Admin) schedule one visit with the existing slot / technician rules (a different time is confirmed by the
    /// customer as for any visit). One active booking per device: a device already booked is moved to the new booking (never booked twice). No booking while a
    /// visit of the request is scheduled or in progress: that visit returns the ready devices, and moving it follows the existing rescheduling.
    /// </summary>
    public async Task<OperationResult<IReadOnlyList<PickupReceiptView>>> BookReturnAsync(Guid customerUserId, Guid requestId, ReturnBookingInput input,
        CancellationToken cancellationToken)
    {
        if (input.PreferredStartsAt is not { } preferred)
            return Invalid<IReadOnlyList<PickupReceiptView>>("preferredStartsAt", "Choose the preferred appointment time.");
        var note = Text.Trim(input.Note, 500);
        var result = await RunAsync(async token =>
        {
            var request = await data.FindRequestAsync(requestId, true, token);
            if (request is null || request.CustomerUserId != customerUserId) return NotFound(AfterSalesErrorCodes.RequestNotFound, "Service request was not found.");
            if (ServiceRequestStatuses.IsFinal(request.Status)) return Bad("The request is closed.");
            var now = time.GetUtcNow();
            if (preferred.ToUniversalTime() <= now) return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, "The preferred time must be in the future.");
            var receipts = (await data.ListPickupReceiptsAsync(request.Id, false, token)).Where(r => r.Status == PickupReceiptStatuses.Confirmed).ToList();
            var offSite = (await data.ListPickupItemsAsync(receipts.Select(r => r.Id).ToList(), true, token))
                .Where(i => i.Status == PickupItemStatuses.UnderRepair).ToList();
            var wanted = (input.PickupItemIds ?? []).Distinct().ToList();
            if (wanted.Any(id => offSite.All(i => i.Id != id))) return NotFound(AfterSalesErrorCodes.PickupItemNotFound, "A device is not off site on this request.");
            var selected = wanted.Count > 0 ? offSite.Where(i => wanted.Contains(i.Id)).ToList() : offSite.Where(i => i.ReturnReadyAt is not null && i.ReturnBookedAt is null).ToList();
            if (selected.Count == 0 || selected.Any(i => i.ReturnReadyAt is null))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ReturnNotReady, "The device is not ready to return yet; we will notify you when it is.");
            if ((await data.ListVisitsAsync(request.Id, false, token)).Any(v => v.Status is VisitStatuses.Scheduled or VisitStatuses.InProgress))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ReturnAlreadyBooked,
                    "A visit of this request is already scheduled: the technician returns the ready devices during it. Confirm the proposed time or ask SmartSolar to move it.");
            // One active appointment per request: devices already booked (not returned yet) move to this booking with the newly selected ones.
            selected = selected.Union(offSite.Where(i => i.ReturnBookedAt is not null)).ToList();
            var bookingId = Guid.NewGuid();
            foreach (var item in selected)
            {
                item.ReturnBookingId = bookingId;
                item.ReturnBookedAt = now;
                item.ReturnPreferredStartsAt = preferred.ToUniversalTime();
                item.UpdatedAt = now;
            }
            request.PreferredStartsAt = preferred.ToUniversalTime();
            Touch(request, now);
            var devices = string.Join(", ", selected.Select(i => i.ReplacementSerialNumber ?? i.OriginalSerialNumber));
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "EQUIPMENT_RETURN_BOOKED", customerUserId,
                $"{devices}: preferred {preferred.ToUniversalTime():O}{(note is null ? "" : $"; {note}")}", now);
            AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Admin, token), "EQUIPMENT_RETURN_BOOKED",
                $"{request.RequestNumber}: the customer booked the return of {devices} for {DisplayTime.Format(preferred, calendar.TimeZone)}; schedule the visit.",
                now, request.Id);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        if (!result.Succeeded) return result.As<IReadOnlyList<PickupReceiptView>>();
        return await ListForCustomerAsync(customerUserId, requestId, cancellationToken);
    }

    /// <summary>
    /// Customer: acknowledges that a device was handed back (repaired, replaced or returned unrepaired) after the technician's verified return. For a device
    /// returned unrepaired this is the customer's receipt confirmation: once every unrepaired device of a request with no repaired work is confirmed, the request
    /// closes as NOT_COMPLETED with the outcome RETURNED_UNREPAIRED (never "repaired"; nothing is refunded).
    /// </summary>
    public async Task<OperationResult<PickupReceiptView>> AcknowledgeReturnAsync(Guid customerUserId, Guid pickupItemId, string? note, CancellationToken cancellationToken)
    {
        Guid receiptId = Guid.Empty;
        var result = await RunAsync(async token =>
        {
            var item = await data.FindPickupItemAsync(pickupItemId, true, token);
            var receipt = item is null ? null : await data.FindPickupReceiptAsync(item.ReceiptId, true, token);
            var request = receipt is null ? null : await data.FindRequestAsync(receipt.RequestId, true, token);
            if (item is null || receipt is null || request?.CustomerUserId != customerUserId)
                return NotFound(AfterSalesErrorCodes.PickupItemNotFound, "Pickup item was not found.");
            receiptId = receipt.Id;
            if (item.Status is not (PickupItemStatuses.Returned or PickupItemStatuses.Replaced)) return Bad("The device has not been returned yet.");
            if (item.ReturnAcknowledgedAt is not null) return OperationResult<bool>.Fail(Noop, "already acknowledged");
            var now = time.GetUtcNow();
            item.ReturnAcknowledgedAt = now;
            item.ReturnAcknowledgementNote = Text.Trim(note, 500);
            item.UpdatedAt = now;
            receipt.UpdatedAt = now;
            receipt.Revision++;
            Touch(request, now);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "EQUIPMENT_RETURN_ACKNOWLEDGED", customerUserId,
                $"{receipt.ReceiptNumber}: {item.ReturnedSerialNumber} ({item.RepairOutcome}){(item.ReturnAcknowledgementNote is { } n ? $"; {n}" : "")}", now);
            if (request.Status == ServiceRequestStatuses.PendingCustomerAcceptance && request.Outcome == ServiceOutcomes.ReturnedUnrepaired
                && await AllUnrepairedReturnsAcknowledgedAsync(request.Id, item.Id, token))
            {
                request.CompletedAt = now;
                AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.NotCompleted, customerUserId, "unrepaired device(s) returned; receipt confirmed by the customer", now);
            }
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        if (result.ErrorCode == Noop || result.Succeeded) return await ReceiptViewAsync(receiptId, forStaff: false, cancellationToken);
        return result.As<PickupReceiptView>();
    }

    /// <summary>Every device of the request handed back unrepaired has the customer's receipt confirmation (<paramref name="justAcknowledged"/> included).</summary>
    public async Task<bool> AllUnrepairedReturnsAcknowledgedAsync(Guid requestId, Guid? justAcknowledged, CancellationToken token)
    {
        var receipts = await data.ListPickupReceiptsAsync(requestId, false, token);
        return (await data.ListPickupItemsAsync(receipts.Select(r => r.Id).ToList(), false, token))
            .Where(i => i.Status == PickupItemStatuses.Returned && i.UnrepairedReturnAuthorizedAt is not null)
            .All(i => i.ReturnAcknowledgedAt is not null || i.Id == justAcknowledged);
    }

    public const string ReturnReadyNotification = "EQUIPMENT_READY_FOR_RETURN";

    /// <summary>The contractual free-replacement decision (diagnosis service; without it — isolated use — the previous remedy-scope rule applies).</summary>
    private async Task<FreeReplacementDecision> FreeReplacementAsync(ServiceRequest request, ServiceItem item, CancellationToken token)
        => diagnosis is not null
            ? await diagnosis.FreeReplacementAsync(request, item, token)
            : new FreeReplacementDecision(OffSiteLabels.IsWarranty(item.Coverage) && WarrantyDiagnosisService.LegacyRemedyCoversReplacement(item),
                Warranty.ReplacementBases.LegacyRemedyScope, null);

    private static void Touch(ServiceRequest request, DateTimeOffset now)
    {
        request.UpdatedAt = now;
        request.Revision++;
    }

    private async Task RecordMismatchAsync(Guid requestId, Guid technicianUserId, string detail, CancellationToken cancellationToken)
        => await data.ExecuteInTransactionAsync<bool>(async token =>
        {
            AfterSalesHistory.Record(data, EventSubjects.Request, requestId, "EQUIPMENT_RETURN_SERIAL_MISMATCH", technicianUserId, detail, time.GetUtcNow());
            await data.SaveChangesAsync(token);
            return (true, true);
        }, cancellationToken);

    private async Task<OperationResult<bool>> RunAsync(Func<CancellationToken, Task<OperationResult<bool>>> change, CancellationToken cancellationToken)
    {
        try
        {
            return await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                var outcome = await change(token);
                if (!outcome.Succeeded) return (outcome, false);
                await data.SaveChangesAsync(token);
                return (outcome, true);
            }, cancellationToken);
        }
        catch (PersistenceConflictException ex) when (ex.Kind == PersistenceConflictException.UniqueViolation)
        {
            var constraint = ex.Constraint ?? "";
            if (constraint.Contains("open_replacement_purchase", StringComparison.OrdinalIgnoreCase))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ReplacementPurchaseRace, "A replacement purchase of this device was opened meanwhile.");
            if (constraint.Contains("active_asset", StringComparison.OrdinalIgnoreCase) || constraint.Contains("equipment_pickup_item.asset_id", StringComparison.OrdinalIgnoreCase))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.EquipmentAlreadyOffSite, "A device of this pickup is already in an active off-site repair.");
            if (constraint.Contains("serial", StringComparison.OrdinalIgnoreCase) || constraint.Contains("installed_asset", StringComparison.OrdinalIgnoreCase))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.DuplicateSerial, "This serial number is already registered or approved.");
            return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, "A photo or a receipt number is already used. Reload and try again.");
        }
        catch (PersistenceConflictException ex) when (ex.Kind == PersistenceConflictException.ExclusionViolation)
        {
            return OperationResult<bool>.Fail(AfterSalesErrorCodes.TechnicianConflict,
                "You have another survey appointment in this hour: finish or reschedule it, or let the customer book the survey normally.");
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<bool>.Fail(AfterSalesErrorCodes.StaleRevision, "The request changed meanwhile. Reload and try again.");
        }
    }

    private const string Noop = "NOOP";

    private static OperationResult<bool> Bad(string message) => OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, message);
    private static OperationResult<bool> NotFound(string code, string message) => OperationResult<bool>.Fail(code, message);
    private static OperationResult<T> Invalid<T>(string field, string message)
        => OperationResult<T>.Fail(AfterSalesErrorCodes.ValidationFailed, "One or more fields are invalid.", new Dictionary<string, string[]> { [field] = [message] });
    private static OperationResult<T> Invalid<T>(Dictionary<string, string[]> errors)
        => OperationResult<T>.Fail(AfterSalesErrorCodes.ValidationFailed, "One or more fields are invalid.", errors);
}
