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
public sealed record ReplacementApprovalInput(string? Manufacturer, string? Model, string? SerialNumber, string? Specifications, string? Reason, Guid? EvidenceFileId);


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
/// Off-site warranty and repair of registered devices (2026-12-08), inside the existing FAULT request workflow. A technician on an IN_PROGRESS repair
/// visit picks up only devices of authorized items (coverage decided, chargeable work paid: the existing authorization), with a photo of each device and
/// of its serial label; the customer acknowledges the receipt in the app before the equipment leaves. While off site, the device is UNDER_REPAIR on the
/// receipt (the asset row and its status are never changed, so warranty, packages and panel counts are unaffected), the request stays READY_FOR_WORK
/// (the authorized work is not done) and cannot be completed. A Manager records the outcome or approves a manufacturer replacement. On a later repair
/// visit the technician verifies the returned serial against the original (or the approved replacement): an unexplained mismatch is refused and audited.
/// Location never decides who pays: the item's coverage (existing Manager decision, quotation and payment) does.
/// </summary>
public sealed class EquipmentPickupHandlers(IAfterSalesUnitOfWork data, FileService files, AfterSalesViews views, WorkingCalendar calendar, TimeProvider time)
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
    /// Creates a pickup receipt (PENDING_ACKNOWLEDGEMENT) during the technician's own IN_PROGRESS repair or rework visit. Every device must be a
    /// registered serialised ACTIVE asset of the request's installation, tied to an AUTHORIZED item of the request (the item's asset, when it names one),
    /// not already off site, with two verified SERVICE_EVIDENCE photos uploaded by the technician (device and serial label, each used once).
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
                if (item.Status != ItemStatuses.Authorized)
                    return Bad("Only authorized work can be taken off site: a Manager decides the coverage and chargeable work is accepted and paid first.");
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
            if (item.RepairOutcome == OffSiteRepairOutcomes.NotRepaired)
                return Bad("The repair failed: the device is replaced, not reinstalled. A Manager must approve the replacement device first.");

            var replaced = item.RepairOutcome == OffSiteRepairOutcomes.ReplacedByManufacturer;
            var expected = replaced ? item.ReplacementSerialNumber! : item.OriginalSerialNumber;
            if (!SameSerial(returned, expected))
            {
                mismatch = (request.Id, $"pickup item {item.Id} ({receipt.ReceiptNumber}): expected {expected}{(replaced ? " (approved replacement)" : " (original)")}, typed {returned}");
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.SerialMismatch,
                    replaced
                        ? "The serial is not the replacement approved by the Manager. The device was not accepted."
                        : "The serial is not the original device's serial. A different device needs a Manager-approved manufacturer replacement first.",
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
            item.ReinstalledAt = now;
            item.UpdatedAt = now;
            if (replaced)
            {
                var original = (await data.FindAssetAsync(item.AssetId, false, token))!;
                if (await data.SerialExistsAsync(item.ReplacementManufacturer!, item.ReplacementSerialNumber!, null, token))
                    return OperationResult<bool>.Fail(AfterSalesErrorCodes.DuplicateSerial, $"Serial {item.ReplacementSerialNumber} of {item.ReplacementManufacturer} is already registered.");
                // Same lineage as an on-site replacement: the original stays (REPLACED once the customer accepts), the new device waits for that acceptance.
                // Owner rule 2026-12-08: the replacement continues the original's remaining warranty (same start and end, never restarted or extended).
                var replacement = new InstalledAsset
                {
                    Id = Guid.NewGuid(), ProjectId = original.ProjectId, AssetType = original.AssetType, ProductId = null, Manufacturer = item.ReplacementManufacturer!,
                    Model = item.ReplacementModel!, SerialNumber = item.ReplacementSerialNumber, PositionCode = original.PositionCode,
                    Status = InstalledAssetStatuses.PendingAcceptance, ReplacesAssetId = original.Id, ServiceRequestId = request.Id,
                    Specifications = item.ReplacementSpecifications, RegisteredByUserId = technicianUserId, RegisteredAt = now,
                    WarrantyMonths = original.WarrantyMonths, WarrantySource = original.WarrantySource, WarrantyStartsAt = original.WarrantyStartsAt,
                    WarrantyEndsAt = original.WarrantyEndsAt,
                };
                data.Add(replacement);
                item.ReplacementAssetId = replacement.Id;
                item.Status = PickupItemStatuses.Replaced;
                AfterSalesHistory.Record(data, EventSubjects.Asset, original.Id, "ASSET_REPLACEMENT_RECORDED", technicianUserId,
                    $"{original.SerialNumber} → {replacement.SerialNumber} (manufacturer replacement, {receipt.ReceiptNumber}, {request.RequestNumber})", now);
            }
            else
            {
                item.Status = PickupItemStatuses.Returned;
            }
            receipt.UpdatedAt = now;
            receipt.Revision++;
            Touch(request, now);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "EQUIPMENT_RETURN_VERIFIED", technicianUserId,
                $"{receipt.ReceiptNumber}: {returned} reinstalled ({item.RepairOutcome}){(Text.Trim(input.Note, 500) is { } note ? $"; {note}" : "")}", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);

        if (mismatch is { } m) await RecordMismatchAsync(m.RequestId, technicianUserId, m.Detail, cancellationToken);
        return result.Succeeded ? await ReceiptViewAsync(receiptId, forStaff: false, cancellationToken) : result.As<PickupReceiptView>();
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
            AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Manager, token), "EQUIPMENT_OFF_SITE",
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
    /// Off-site result of a device of an acknowledged receipt (Manager / Admin).
    /// <list type="bullet">
    /// <item>REPAIRED: the device is back at the company (<c>receivedBackAt</c>, default now); the technician then verifies its serial on site.</item>
    /// <item>NOT_REPAIRED (owner rule 2026-12-08): the repair failed. With the manufacturer's / workshop's evidence and the original device's disposition, the
    /// internal replacement handling starts at once — the customer is informed and chooses nothing, nothing is charged, the broken device is not reinstalled.
    /// A Manager then approves the actual replacement device (<see cref="ApproveReplacementAsync"/>). Repeating NOT_REPAIRED changes nothing (idempotent).
    /// For an item that is not warranty-covered the funding of a replacement is undefined: the case stays internal (blocker shown to the Manager).</item>
    /// </list>
    /// Final once NOT_REPAIRED was recorded or a replacement approved; REPAIRED may be corrected until the return is verified.
    /// </summary>
    public async Task<OperationResult<PickupReceiptView>> RecordOutcomeAsync(Guid managerUserId, Guid pickupItemId, OffSiteOutcomeInput input, CancellationToken cancellationToken)
    {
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
                    : Bad("The repair was recorded as failed and the replacement handling started; approve the replacement device instead.");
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
                AfterSalesHistory.Record(data, EventSubjects.Request, request!.Id, "OFF_SITE_OUTCOME_RECORDED", managerUserId,
                    $"{receipt.ReceiptNumber}: {item.OriginalSerialNumber} {outcome}{(item.ProgressNote is { } note ? $"; {note}" : "")}", now);
                AfterSalesHistory.Notify(data, request.CustomerUserId, "EQUIPMENT_RETURNED_TO_COMPANY",
                    $"{request.RequestNumber}: device {item.OriginalSerialNumber} is back ({outcome}); we will plan its reinstallation.", now, request.Id);
                return OperationResult<bool>.Ok(true);
            }
            var coverage = (await data.ListItemsAsync(request!.Id, false, token)).FirstOrDefault(i => i.Id == item.ServiceItemId)?.Coverage ?? ItemCoverages.Pending;
            var evidence = Evidence(request.Id, null, input.EvidenceFileId!.Value, $"repair failed {receipt.ReceiptNumber}: {item.OriginalSerialNumber}", managerUserId, now);
            item.OutcomeEvidenceId = evidence.Id;
            item.OriginalDisposition = disposition;
            item.ReplacementRequiredAt = now;
            var covered = OffSiteLabels.IsWarranty(coverage);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "REPLACEMENT_INITIATED", managerUserId,
                $"{receipt.ReceiptNumber}: {item.OriginalSerialNumber} not repaired ({disposition}); replacement handling started"
                + (covered ? "" : $"; {ReplacementBlockers.FinancialEligibilityUnresolved}: item coverage {coverage}"), now);
            AfterSalesHistory.Record(data, EventSubjects.Asset, item.AssetId, "REPAIR_FAILED", managerUserId, $"{receipt.ReceiptNumber}: {disposition}", now);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "EQUIPMENT_REPLACEMENT_INITIATED",
                $"{request.RequestNumber}: thiết bị {item.OriginalSerialNumber} không sửa được; SmartSolar đang xử lý thay thế, bạn không cần thao tác gì thêm.", now, request.Id);
            AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Manager, token), "EQUIPMENT_REPLACEMENT_REQUIRED",
                covered
                    ? $"{request.RequestNumber}: {item.OriginalSerialNumber} could not be repaired; record and approve the replacement device."
                    : $"{request.RequestNumber}: {item.OriginalSerialNumber} could not be repaired; its item is {coverage}, the funding of a replacement is not defined.",
                now, request.Id);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        if (result.ErrorCode == Noop) return await ReceiptViewAsync(receiptId, forStaff: true, cancellationToken);
        return result.Succeeded ? await ReceiptViewAsync(receiptId, forStaff: true, cancellationToken) : result.As<PickupReceiptView>();
    }

    /// <summary>
    /// Approves a manufacturer replacement of an off-site device (Manager authority; Admin as the existing fallback of Manager endpoints): manufacturer,
    /// model, serial, specifications, reason and the manufacturer's supporting evidence (a verified SERVICE_EVIDENCE file uploaded by the approver) are
    /// required. The serial must differ from the original, be unregistered and not approved for another device. Final for the device; the original asset is
    /// never changed. The technician then verifies exactly this serial on site.
    /// </summary>
    public async Task<OperationResult<PickupReceiptView>> ApproveReplacementAsync(Guid managerUserId, Guid pickupItemId, ReplacementApprovalInput input,
        CancellationToken cancellationToken)
    {
        var manufacturer = Text.Trim(input.Manufacturer, 100)?.ToUpperInvariant();
        var model = Text.Trim(input.Model, 100);
        var serial = Text.Trim(input.SerialNumber, 100)?.ToUpperInvariant();
        var specifications = Text.Trim(input.Specifications, 500);
        var reason = Text.Trim(input.Reason, 500);
        var errors = new Dictionary<string, string[]>();
        if (manufacturer is null) errors["manufacturer"] = ["Required (at most 100 characters)."];
        if (model is null) errors["model"] = ["Required (at most 100 characters)."];
        if (serial is null) errors["serialNumber"] = ["Required (at most 100 characters)."];
        if (specifications is null) errors["specifications"] = ["Required: the essential technical specification of the replacement (at most 500 characters)."];
        if (errors.Count > 0) return Invalid<PickupReceiptView>(errors);
        if (reason is null) return OperationResult<PickupReceiptView>.Fail(AfterSalesErrorCodes.ReasonRequired, "Explain why the manufacturer replaced the device.");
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
            // No free replacement outside the approved coverage, and no invented price: a non-warranty item stays an internal case.
            var coverage = (await data.ListItemsAsync(request!.Id, false, token)).FirstOrDefault(i => i.Id == item.ServiceItemId)?.Coverage ?? ItemCoverages.Pending;
            if (!OffSiteLabels.IsWarranty(coverage))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ReplacementFundingUnresolved,
                    $"The item is {coverage}: who pays for a replacement device is not defined. Resolve it outside this flow; nothing is approved or charged.");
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
            item.UpdatedAt = now;
            receipt.UpdatedAt = now;
            receipt.Revision++;
            Touch(request, now);
            AfterSalesHistory.Record(data, EventSubjects.Asset, item.AssetId, "MANUFACTURER_REPLACEMENT_APPROVED", managerUserId,
                $"{item.OriginalSerialNumber} → {serial} ({manufacturer} {model}); {reason}", now);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "MANUFACTURER_REPLACEMENT_APPROVED", managerUserId,
                $"{receipt.ReceiptNumber}: {item.OriginalSerialNumber} → {serial}; {reason}", now);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "EQUIPMENT_REPLACEMENT_APPROVED",
                $"{request.RequestNumber}: the manufacturer replaced device {item.OriginalSerialNumber} with {serial}.", now, request.Id);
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
                    Status = InstalledAssetStatuses.Active, Specifications = lot.Specifications,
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
                        Kind = allocation.Kind, UnitCount = 1, CreatedAt = now,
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
            if (constraint.Contains("active_asset", StringComparison.OrdinalIgnoreCase) || constraint.Contains("equipment_pickup_item.asset_id", StringComparison.OrdinalIgnoreCase))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.EquipmentAlreadyOffSite, "A device of this pickup is already in an active off-site repair.");
            if (constraint.Contains("serial", StringComparison.OrdinalIgnoreCase) || constraint.Contains("installed_asset", StringComparison.OrdinalIgnoreCase))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.DuplicateSerial, "This serial number is already registered or approved.");
            return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, "A photo or a receipt number is already used. Reload and try again.");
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
