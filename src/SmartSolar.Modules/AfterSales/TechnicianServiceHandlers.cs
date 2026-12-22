using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Scheduling.Domain;

namespace SmartSolar.Modules.AfterSales;

/// <param name="FaultCode">Registered, active fault code applicable to the asset (Business V3); free text never replaces it.</param>
/// <param name="Unresolved">The fault is not in the catalog: record <paramref name="ObservedCondition"/>; a Manager classifies it (no code, no decision).</param>
/// <param name="RepairMethod">Proposed technical method (ON_SITE, OFF_SITE, REPLACEMENT); the backend decides the coverage from it automatically (2026-12-14).</param>
public sealed record DiagnosedItemInput(Guid? AssetId, string? Description, string? Diagnosis, string? RequiredParts, string? FaultCode = null,
    bool Unresolved = false, string? ObservedCondition = null, string? Cause = null, string? RepairMethod = null);

public sealed record ItemResultInput(Guid ItemId, string? WorkResult, string? PartsUsed);

/// <summary>A complete replacement of an installed asset: the old record is kept, the new one waits for the customer's acceptance.</summary>
/// <param name="ProductId">A PURCHASED (chargeable) replacement: the catalog product sold, whose active manufacturer policy becomes the new device's warranty.</param>
public sealed record ReplacementInput(Guid ReplacedAssetId, string? Manufacturer, string? Model, string? SerialNumber, string? Specifications, Guid? ProductId = null);

public sealed record TechnicianVisitView(Guid VisitId, Guid RequestId, string RequestNumber, string RequestKind, string Purpose, string Status, string? AssignmentStatus,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt, bool CustomerConfirmationRequired, DateTimeOffset? CustomerConfirmedAt, string? SiteAddress, string Description,
    IReadOnlyList<ServiceItemView> Items, IReadOnlyList<AssetView> Assets, bool WaitingOnSite, IReadOnlyList<ServiceEvidenceView> Evidence);

/// <summary>
/// Technician side: accept or decline an assigned visit, start it, add verified photos, report the diagnosis (or no fault), optionally
/// stay on site and continue as the repair in the same visit, add items found during repair, report the completed work (parts used,
/// replacements) and report customer absence. A technician only sees
/// and changes visits assigned to them.
/// </summary>
public sealed class TechnicianServiceHandlers(IAfterSalesUnitOfWork data, FileService files, WorkingCalendar calendar, TimeProvider time,
    WarrantyDiagnosisService? diagnosis = null)
{
    /// <summary>How long before the planned start the technician may start the visit.</summary>
    public static readonly TimeSpan EarlyStart = TimeSpan.FromHours(2);

    public async Task<IReadOnlyList<TechnicianVisitView>> ListAsync(Guid technicianUserId, CancellationToken cancellationToken)
    {
        var list = new List<TechnicianVisitView>();
        foreach (var visit in (await data.ListVisitsForTechnicianAsync(technicianUserId, cancellationToken)).Where(v => v.Status != VisitStatuses.Cancelled))
            list.Add(await ViewAsync(visit, cancellationToken));
        return list;
    }

    /// <summary>One page of the technician's visits (SQL paging; by start). Each row is built like the list (bounded by the page size).</summary>
    public async Task<Common.Paging.PagedResult<TechnicianVisitView>> PageAsync(Guid technicianUserId, Common.Paging.PageRequest page, CancellationToken cancellationToken)
    {
        var (rows, total) = await data.PageVisitsForTechnicianAsync(technicianUserId, page.Skip, page.PageSize, cancellationToken);
        var list = new List<TechnicianVisitView>();
        foreach (var visit in rows) list.Add(await ViewAsync(visit, cancellationToken));
        return page.Result(list, total);
    }

    public async Task<OperationResult<TechnicianVisitView>> GetAsync(Guid technicianUserId, Guid visitId, CancellationToken cancellationToken)
        => await data.FindVisitAsync(visitId, false, cancellationToken) is { } visit && visit.TechnicianUserId == technicianUserId
            ? OperationResult<TechnicianVisitView>.Ok(await ViewAsync(visit, cancellationToken))
            : NotFound();

    // ================================================================== assignment

    /// <summary>Accepts the assignment, or declines it with a reason (the request goes back to the Manager for another technician).</summary>
    public Task<OperationResult<TechnicianVisitView>> RespondAsync(Guid technicianUserId, Guid visitId, bool accept, string? reason, CancellationToken cancellationToken)
    {
        var why = Text.Trim(reason, 500);
        if (!accept && why is null) return Task.FromResult(Fail(AfterSalesErrorCodes.ReasonRequired, "A decline reason is required."));
        return MutateAsync(technicianUserId, visitId, async (visit, assignment, request, now, token) =>
        {
            if (assignment?.Status != AssignmentStatuses.Pending || visit.Status != VisitStatuses.Scheduled) return Bad("This assignment is not waiting for your answer.");
            assignment.RespondedAt = now;
            if (accept)
            {
                assignment.Status = AssignmentStatuses.Accepted;
                AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "VISIT_ACCEPTED", technicianUserId, $"{visit.Purpose} visit", now);
                return OperationResult<bool>.Ok(true);
            }
            assignment.Status = AssignmentStatuses.Declined;
            assignment.ResponseReason = why;
            assignment.ClosedAt = now;
            visit.Status = VisitStatuses.Declined;
            AfterSalesWorkflow.Move(data, request, StatusBefore(visit, request), technicianUserId, $"visit declined: {why}", now);
            AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Admin, token), "VISIT_DECLINED",
                $"{request.RequestNumber}: the technician declined the visit ({why}).", now, request.Id);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>
    /// Starts an accepted visit (from two hours before its planned start). A repair can only start on authorized items, so chargeable
    /// work never starts before its quotation is paid; a time the Manager proposed must have been confirmed by the customer.
    /// </summary>
    public Task<OperationResult<TechnicianVisitView>> StartAsync(Guid technicianUserId, Guid visitId, CancellationToken cancellationToken)
        => MutateAsync(technicianUserId, visitId, async (visit, assignment, request, now, token) =>
        {
            if (assignment?.Status != AssignmentStatuses.Accepted || visit.Status != VisitStatuses.Scheduled) return Bad("Accept the visit first.");
            if (visit.CustomerConfirmationRequired && visit.CustomerConfirmedAt is null) return Bad("The customer has not confirmed this appointment yet.");
            if (now < visit.StartsAt - EarlyStart) return Bad("The visit cannot start this early.");
            if (visit.Purpose == VisitPurposes.Repair && !(await data.ListItemsAsync(request.Id, false, token)).Any(i => i.Status == ItemStatuses.Authorized)
                && !await HasBookedReturnAsync(request.Id, token))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.PaymentRequired, "No authorized work: chargeable items must be accepted and paid first.");
            visit.Status = VisitStatuses.InProgress;
            visit.StartedAt = now;
            AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.InProgress, technicianUserId, $"{visit.Purpose} visit started", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);

    /// <summary>Adds a verified SERVICE_EVIDENCE photo uploaded by the technician to an open visit.</summary>
    public async Task<OperationResult<TechnicianVisitView>> AddEvidenceAsync(Guid technicianUserId, Guid visitId, Guid fileId, string? caption, CancellationToken cancellationToken)
    {
        var verified = await files.RequireVerifiedAsync([fileId], FilePurposes.ServiceEvidence, technicianUserId, cancellationToken);
        if (!verified.Succeeded) return verified.As<TechnicianVisitView>();
        if (await data.IsEvidenceFileUsedAsync(fileId, cancellationToken)) return Fail(AfterSalesErrorCodes.ValidationFailed, "This photo is already attached.");
        return await MutateAsync(technicianUserId, visitId, (visit, _, request, now, _) =>
        {
            if (!VisitStatuses.IsOpen(visit.Status)) return Task.FromResult(Bad("Photos are added while the visit is open."));
            data.Add(new ServiceEvidence { Id = Guid.NewGuid(), RequestId = request.Id, VisitId = visit.Id, FileId = fileId, Caption = Text.Trim(caption, 300),
                AddedByUserId = technicianUserId, AddedAt = now });
            return Task.FromResult(OperationResult<bool>.Ok(true));
        }, cancellationToken);
    }

    // ================================================================== reports

    /// <summary>
    /// Reports an inspection: the diagnosed items (a Manager then decides coverage per item) or no fault found (the customer only has to
    /// confirm; nothing is charged). At least one photo of the visit is required. With <paramref name="stayOnSite"/> the technician keeps
    /// the visit open to repair during the same visit once the work is authorized (see <see cref="ContinueWithRepairAsync"/>).
    /// </summary>
    public Task<OperationResult<TechnicianVisitView>> ReportInspectionAsync(Guid technicianUserId, Guid visitId, string? report, bool noFaultFound,
        IReadOnlyList<DiagnosedItemInput> items, bool stayOnSite, CancellationToken cancellationToken)
    {
        if (noFaultFound && stayOnSite) return Task.FromResult(Fail(AfterSalesErrorCodes.ValidationFailed, "Nothing to repair when no fault was found."));
        var text = Text.Trim(report, 4000);
        if (text is null) return Task.FromResult(Fail(AfterSalesErrorCodes.ValidationFailed, "Describe what you inspected and found."));
        if (noFaultFound == (items.Count > 0)) return Task.FromResult(Fail(AfterSalesErrorCodes.ValidationFailed, "Report either diagnosed items or no fault found."));
        return MutateAsync(technicianUserId, visitId, async (visit, assignment, request, now, token) =>
        {
            if (visit.Purpose != VisitPurposes.Inspection || visit.Status != VisitStatuses.InProgress) return Bad("Start the inspection first.");
            if (visit.Report is not null) return Bad("The diagnosis of this visit was already reported.");
            if (!await HasEvidenceAsync(request.Id, visit.Id, token)) return OperationResult<bool>.Fail(AfterSalesErrorCodes.EvidenceRequired, "Add at least one photo.");
            var assets = await data.ListAssetsAsync(request.ProjectId, false, token);
            foreach (var input in items)
            {
                var description = Text.Trim(input.Description, 500);
                var diagnosis = Text.Trim(input.Diagnosis, 2000);
                if (description is null || diagnosis is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, "Every item needs a description and a diagnosis.");
                if (input.AssetId is { } assetId && assets.All(a => a.Id != assetId)) return OperationResult<bool>.Fail(AfterSalesErrorCodes.AssetNotFound, "Asset was not found.");
                var item = NewItem(request.Id, input, description, diagnosis, technicianUserId, supplementary: false, now);
                if (await StructuredDiagnosisAsync(request, item, assets, input, token) is { } invalid) return invalid;
                data.Add(item);
            }
            await NotifyUnresolvedAsync(request, items, now, token);
            if (stayOnSite)
            {
                // The diagnosis is recorded, the visit and its reserved interval stay open.
                visit.Report = text;
                AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "TECHNICIAN_WAITING_ON_SITE", technicianUserId,
                    $"diagnosis reported; the technician can repair during this visit until {visit.EndsAt:O}", now);
            }
            else
            {
                CloseVisit(visit, assignment, text, now);
            }
            if (noFaultFound)
            {
                request.Outcome = ServiceOutcomes.NoFaultFound;
                AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.PendingCustomerAcceptance, technicianUserId, "no fault found", now);
                AfterSalesHistory.Notify(data, request.CustomerUserId, "NO_FAULT_FOUND", $"No fault was found for {request.RequestNumber}. Please confirm the result.", now, request.Id);
            }
            else
            {
                AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.AwaitingDecision, technicianUserId, $"{items.Count} item(s) diagnosed", now);
                // 2026-12-14: no Manager approval — the backend decides each item from the technician's facts and the contract snapshots. Covered items are
                // authorized at once (the technician who stayed on site can start), chargeable ones go to the quotation, missing facts come back to the technician.
                await AutomaticCoverage.RunAsync(data, diagnosis, request, technicianUserId, now, token);
            }
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>
    /// "Bắt đầu làm" — same-visit repair: the technician who stayed on site continues the inspection visit as the repair visit. Allowed only when every item
    /// is authorized (covered items by the automatic entitlement evaluation, chargeable quotations accepted and paid: the request is READY_FOR_WORK), the parts
    /// are available and the visit's reserved interval has not ended (no new booking, so no scheduling conflict). No estimated completion time is asked
    /// (2026-12-14): the actual start is recorded now and the actual completion when the technician reports the work ("Hoàn thành sửa chữa"); the reserved
    /// interval keeps protecting the technician's schedule. <paramref name="estimatedMinutes"/> is accepted for older clients and ignored.
    /// </summary>
    public Task<OperationResult<TechnicianVisitView>> ContinueWithRepairAsync(Guid technicianUserId, Guid visitId, int? estimatedMinutes, bool partsAvailable,
        CancellationToken cancellationToken)
    {
        _ = estimatedMinutes;
        return MutateAsync(technicianUserId, visitId, (visit, assignment, request, now, _) =>
        {
            if (!VisitStatuses.IsWaitingOnSite(visit) || assignment?.Status != AssignmentStatuses.Accepted)
                return Task.FromResult(Bad("Only an inspection whose diagnosis you reported while staying on site can continue as a repair."));
            if (request.Status != ServiceRequestStatuses.ReadyForWork)
                return Task.FromResult(OperationResult<bool>.Fail(AfterSalesErrorCodes.PaymentRequired,
                    "The work is not authorized yet: every item needs its warranty entitlement (supply the missing inspection facts) and chargeable quotations must be "
                    + "accepted and paid."));
            if (!partsAvailable)
                return Task.FromResult(OperationResult<bool>.Fail(AfterSalesErrorCodes.PartsUnavailable, "Finish the visit; the repair is planned when the parts are available."));
            if (now >= visit.EndsAt)
                return Task.FromResult(OperationResult<bool>.Fail(AfterSalesErrorCodes.RepairTimeInsufficient,
                    $"The interval reserved for this visit ended at {visit.EndsAt:O}. Finish the visit; a separate repair visit is planned."));
            visit.Purpose = VisitPurposes.Repair;
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "VISIT_CONTINUED_AS_REPAIR", technicianUserId,
                $"same-visit repair started at {now:O} (visit reserved until {visit.EndsAt:O})", now);
            AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.InProgress, technicianUserId, "repair started during the inspection visit", now);
            return Task.FromResult(OperationResult<bool>.Ok(true));
        }, cancellationToken);
    }

    /// <summary>
    /// Ends an on-site wait without repairing (not authorized in time, parts missing, not enough time). The inspection is kept as
    /// reported; the request continues with the decision / quotation flow and a Manager schedules a separate repair visit.
    /// </summary>
    public Task<OperationResult<TechnicianVisitView>> FinishOnSiteWaitAsync(Guid technicianUserId, Guid visitId, string? note, CancellationToken cancellationToken)
        => MutateAsync(technicianUserId, visitId, (visit, assignment, request, now, _) =>
        {
            if (!VisitStatuses.IsWaitingOnSite(visit)) return Task.FromResult(Bad("This visit is not waiting on site."));
            CloseOnSiteWait(data, visit, assignment, request, technicianUserId, Text.Trim(note, 500) ?? "finished by the technician", now);
            return Task.FromResult(OperationResult<bool>.Ok(true));
        }, cancellationToken);

    /// <summary>Closes an on-site wait as a normal reported inspection (also used by the sweep when the reserved interval ended).</summary>
    public static void CloseOnSiteWait(IAfterSalesUnitOfWork data, ServiceVisit visit, InstallationAssignment? assignment, ServiceRequest request, Guid? actorUserId,
        string reason, DateTimeOffset now)
    {
        CloseVisit(visit, assignment, visit.Report!, now);
        AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "ON_SITE_WAIT_ENDED", actorUserId, $"{reason}; a separate repair visit is needed", now);
    }

    /// <summary>
    /// A further fault found during a repair. It needs its own coverage decision and, when chargeable, a separate supplementary quotation;
    /// the already authorized work may continue and the paid quotation never changes.
    /// </summary>
    public Task<OperationResult<TechnicianVisitView>> AddSupplementaryItemAsync(Guid technicianUserId, Guid visitId, DiagnosedItemInput input, CancellationToken cancellationToken)
    {
        var description = Text.Trim(input.Description, 500);
        var diagnosis = Text.Trim(input.Diagnosis, 2000);
        if (description is null || diagnosis is null) return Task.FromResult(Fail(AfterSalesErrorCodes.ValidationFailed, "The item needs a description and a diagnosis."));
        return MutateAsync(technicianUserId, visitId, async (visit, _, request, now, token) =>
        {
            // Repairs, and (2026-11-18) the paid visit of a one-time maintenance: extra chargeable work gets its own decision and supplementary quotation.
            var additionalWorkAllowed = visit.Purpose is VisitPurposes.Repair or VisitPurposes.Rework
                                        || visit.Purpose == VisitPurposes.Maintenance && request.Kind == ServiceRequestKinds.OneTimeMaintenance;
            if (!additionalWorkAllowed || visit.Status != VisitStatuses.InProgress) return Bad("Additional faults are reported during a repair.");
            var assets = await data.ListAssetsAsync(request.ProjectId, false, token);
            if (input.AssetId is { } assetId && assets.All(a => a.Id != assetId)) return OperationResult<bool>.Fail(AfterSalesErrorCodes.AssetNotFound, "Asset was not found.");
            var item = NewItem(request.Id, input, description, diagnosis, technicianUserId, supplementary: true, now);
            // A supplementary fault is diagnosed and re-evaluated like any other: the authorized scope never grows silently.
            if (await StructuredDiagnosisAsync(request, item, assets, input, token) is { } invalid) return invalid;
            data.Add(item);
            await NotifyUnresolvedAsync(request, [input], now, token);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "SUPPLEMENTARY_ITEM_FOUND", technicianUserId, description, now);
            // Decided automatically like any diagnosed item (the work on site keeps the request status until the report).
            await AutomaticCoverage.RunAsync(data, diagnosisService, request, technicianUserId, now, token);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>A device of the request is ready to return and booked by the customer (a return visit has work even without an authorized item).</summary>
    private async Task<bool> HasBookedReturnAsync(Guid requestId, CancellationToken token)
    {
        var receipts = await data.ListPickupReceiptsAsync(requestId, false, token);
        return (await data.ListPickupItemsAsync(receipts.Select(r => r.Id).ToList(), false, token))
            .Any(i => i.Status == PickupItemStatuses.UnderRepair && i.ReturnReadyAt is not null && i.ReturnBookedAt is not null);
    }

    /// <summary>
    /// Reports finished repair, rework or maintenance work (server time = completion time). Authorized items reported here become DONE;
    /// replacements are stored as PENDING_ACCEPTANCE assets (serial numbers must not clash). For paid repair work the repair warranty starts
    /// now (months from the paid quotation); a corrective rework report restarts it. Maintenance waits for the customer's acceptance.
    /// </summary>
    public Task<OperationResult<TechnicianVisitView>> ReportWorkAsync(Guid technicianUserId, Guid visitId, string? report, IReadOnlyList<ItemResultInput> results,
        IReadOnlyList<ReplacementInput> replacements, string? findingNote, CancellationToken cancellationToken)
    {
        var text = Text.Trim(report, 4000);
        if (text is null) return Task.FromResult(Fail(AfterSalesErrorCodes.ValidationFailed, "Describe the work you did."));
        return MutateAsync(technicianUserId, visitId, async (visit, assignment, request, now, token) =>
        {
            if (visit.Purpose == VisitPurposes.Inspection || visit.Status != VisitStatuses.InProgress) return Bad("Start the work first.");
            if (!await HasEvidenceAsync(request.Id, visit.Id, token)) return OperationResult<bool>.Fail(AfterSalesErrorCodes.EvidenceRequired, "Add at least one photo.");
            // Off-site repair (2026-12-08): a pickup of this visit must be acknowledged (or withdrawn) first, and an item whose device is still off site
            // is not done: it is reported once the device is returned and reinstalled.
            var receipts = await data.ListPickupReceiptsAsync(request.Id, false, token);
            if (receipts.Any(r => r.VisitId == visit.Id && r.Status == PickupReceiptStatuses.PendingAcknowledgement))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.PickupAcknowledgementRequired,
                    "The customer has not acknowledged the pickup receipt of this visit yet: ask them to acknowledge it, or withdraw it.");
            var offSiteItems = (await data.ListPickupItemsAsync(receipts.Select(r => r.Id).ToList(), false, token))
                .Where(i => i.Status == PickupItemStatuses.UnderRepair).Select(i => i.ServiceItemId).ToHashSet();
            if (results.FirstOrDefault(r => offSiteItems.Contains(r.ItemId)) is { } offSite)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.EquipmentOffSite, $"Item {offSite.ItemId}: its device is off site; report it once the device is returned and reinstalled.");
            var items = await data.ListItemsAsync(request.Id, true, token);
            // 2026-12-22: a structured REPLACEMENT item is done only once its device is actually replaced (or was repaired off site after all), checked
            // before anything changes. An item whose device could not be replaced is left out of the report: it stays authorized for another visit.
            var (missingDevices, repairedOffSite) = await ReplacementCompletionAsync(request, items, results, replacements, receipts, token);
            if (missingDevices.Count > 0)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ReplacementDeviceRequired,
                    $"{string.Join("; ", missingDevices.Select(m => $"Item {m.ItemId}: its device {m.SerialNumber ?? m.AssetId.ToString()} is not replaced"))}. "
                    + "Add the replacement device to this report (replacements: catalog product and serial number), or leave the item out of the report when the "
                    + "device could not be replaced (the item stays authorized for another visit). Nothing was changed.",
                    new { items = missingDevices });
            var repairedPaidWork = false;
            foreach (var result in results)
            {
                var item = items.FirstOrDefault(i => i.Id == result.ItemId);
                if (item is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.ItemNotFound, "Item was not found.");
                if (item.Status is not (ItemStatuses.Authorized or ItemStatuses.Done)) return Bad("Only authorized work can be reported (paid items must be paid first).");
                item.Status = ItemStatuses.Done;
                item.WorkResult = Text.Trim(result.WorkResult, 2000);
                item.PartsUsed = Text.Trim(result.PartsUsed, 1000);
                item.UpdatedAt = now;
                repairedPaidWork |= ItemCoverages.NeedsQuotation(item);
            }
            // Business V3: a device is replaced only under an accepted REPLACEMENT method of an authorized item for that device (accepted with the automatic
            // coverage decision since 2026-12-14). 2026-12-18: on every request — a request without such an item (legacy items only, maintenance without
            // inspection) no longer registers a device swap, except the legacy cases recorded before structured diagnosis (LegacyReplacementAsync).
            if (replacements.Count > 0)
            {
                var paid = (await data.ListQuotationsAsync(request.Id, false, token)).Where(q => q.Status == QuotationStatuses.Paid).ToList();
                foreach (var replacement in replacements)
                {
                    if (items.Any(i => i.AssetId == replacement.ReplacedAssetId && i.DiagnosisState is not null && i.RepairMethod == RepairMethods.Replacement
                                       && i.RepairMethodApprovedAt is not null && i.Status is ItemStatuses.Authorized or ItemStatuses.Done))
                        continue;
                    if (items.Any(i => i.AssetId == replacement.ReplacedAssetId && LegacyReplacement(i, paid))) continue;
                    return OperationResult<bool>.Fail(AfterSalesErrorCodes.RepairMethodNotApproved,
                        $"Asset {replacement.ReplacedAssetId}: replacement is not an approved, authorized repair method of a diagnosed item of this request. A new "
                        + "device the customer pays for is bought through the REPLACEMENT_PURCHASE workflow.");
                }
            }
            var replacementError = await AddReplacementsAsync(request, replacements, technicianUserId, now, token);
            if (replacementError is not null) return replacementError;
            // 2026-12-18: a damaged / non-operational device whose repair item is reported done is operational again (a replaced device keeps its condition
            // as history and becomes REPLACED at the customer's acceptance instead).
            // A REPLACEMENT item whose device the off-site repair returned repaired and reinstalled is operational again too (2026-12-22).
            foreach (var repaired in items.Where(i => results.Any(r => r.ItemId == i.Id) && i.AssetId is not null
                                                       && (i.RepairMethod != RepairMethods.Replacement || repairedOffSite.Contains(i.Id))
                                                       && replacements.All(r => r.ReplacedAssetId != i.AssetId)))
            {
                if (await data.FindAssetAsync(repaired.AssetId!.Value, true, token) is not { NonOperationalSince: not null } device) continue;
                AfterSalesHistory.Record(data, EventSubjects.Asset, device.Id, "ASSET_OPERATIONAL_AGAIN", technicianUserId,
                    $"repaired ({request.RequestNumber}, item {repaired.Id}); was non-operational since {device.NonOperationalSince:O}: {device.NonOperationalReason}", now);
                device.NonOperationalSince = null;
                device.NonOperationalReason = null;
            }

            // A same-visit repair keeps the inspection report in front of the work report.
            CloseVisit(visit, assignment, visit.Report is { } inspectionReport ? $"{inspectionReport}\n\n{text}" : text, now);
            visit.FindingNote = Text.Trim(findingNote, 2000);
            if (request.Kind == ServiceRequestKinds.OneTimeMaintenance && items.Count == 0)
            {
                request.Outcome = ServiceOutcomes.MaintenanceDone;
                AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.PendingCustomerAcceptance, technicianUserId, "maintenance reported", now);
            }
            else if (request.Kind == ServiceRequestKinds.OneTimeMaintenance)
            {
                // Inspected one-time maintenance: an additional item found on site (pending decision / quotation) is handled before acceptance.
                var next = AfterSalesWorkflow.NextStatus(items);
                if (next == ServiceRequestStatuses.PendingCustomerAcceptance) request.Outcome = ServiceOutcomes.MaintenanceDone;
                AfterSalesWorkflow.Move(data, request, next, technicianUserId, "maintenance reported", now);
            }
            else
            {
                // Paid repair warranty: from this verified completion report (a corrective rework report restarts it).
                var months = (await data.ListQuotationsAsync(request.Id, false, token)).Where(q => q.Status == QuotationStatuses.Paid).Max(q => q.RepairWarrantyMonths);
                if ((repairedPaidWork || visit.Purpose == VisitPurposes.Rework && request.RepairWarrantyStartsAt is not null) && months is { } m)
                {
                    request.RepairWarrantyMonths = m;
                    request.RepairWarrantyStartsAt = now;
                    request.RepairWarrantyEndsAt = AfterSalesRules.AddMonths(now, m, calendar.TimeZone);
                    // Item-level repair warranty (Business V3): it covers the repaired item's equipment and fault only, never unrelated equipment, and never
                    // restarts the equipment's manufacturer warranty.
                }
                // Item-level repair warranty (Business V3): each completed structured item from its own repair-policy snapshot (paid or covered work alike);
                // it covers that item's equipment / workmanship and fault only and never restarts the equipment's manufacturer warranty.
                if (diagnosis is not null)
                    await diagnosis.StartRepairWarrantiesAsync(items.Where(i => results.Any(r => r.ItemId == i.Id)), now, token);
                var next = AfterSalesWorkflow.NextStatus(items);
                if (next == ServiceRequestStatuses.PendingCustomerAcceptance) request.Outcome = ServiceOutcomes.Repaired;
                // Every item declined because its device came back unrepaired (2026-12-12): not cancelled and never "repaired" — the customer confirms the
                // receipt of the returned device(s), which closes the request as NOT_COMPLETED / RETURNED_UNREPAIRED.
                var unrepaired = next == ServiceRequestStatuses.Cancelled
                    ? (await data.ListPickupItemsAsync(receipts.Select(r => r.Id).ToList(), false, token))
                        .Where(i => i.Status == PickupItemStatuses.Returned && i.UnrepairedReturnAuthorizedAt is not null).ToList()
                    : [];
                if (unrepaired.Count > 0)
                {
                    request.Outcome = ServiceOutcomes.ReturnedUnrepaired;
                    // Receipt already confirmed by the customer (before this report): closed at once.
                    next = unrepaired.All(i => i.ReturnAcknowledgedAt is not null) ? ServiceRequestStatuses.NotCompleted : ServiceRequestStatuses.PendingCustomerAcceptance;
                    if (next == ServiceRequestStatuses.NotCompleted) request.CompletedAt = now;
                }
                else if (next == ServiceRequestStatuses.Cancelled
                         && (await data.ListReplacementPurchasesForItemsAsync(items.Select(i => i.Id).ToList(), token)).Count > 0)
                {
                    // 2026-12-18: every item ended because the customer buys a replacement under a new contract (on-site purchase): not repaired, not cancelled.
                    request.Outcome = ServiceOutcomes.ReplacementPurchase;
                    request.CompletedAt = now;
                    next = ServiceRequestStatuses.NotCompleted;
                }
                AfterSalesWorkflow.Move(data, request, next, technicianUserId, "work reported", now);
            }
            if (request.Status == ServiceRequestStatuses.PendingCustomerAcceptance)
                AfterSalesHistory.Notify(data, request.CustomerUserId, "ACCEPTANCE_REQUESTED",
                    request.Outcome == ServiceOutcomes.ReturnedUnrepaired
                        ? $"{request.RequestNumber}: please confirm that you received the device(s) returned unrepaired."
                        : $"{request.RequestNumber} is done. Please accept or reject the result.", now, request.Id);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>
    /// The customer was absent or the work could not be done. Nothing is charged and no maintenance visit is used: a maintenance booking is
    /// closed as NOT_COMPLETED and the visit can be booked again; other work goes back to the Manager for another appointment.
    /// </summary>
    public Task<OperationResult<TechnicianVisitView>> ReportAbsenceAsync(Guid technicianUserId, Guid visitId, string? note, CancellationToken cancellationToken)
    {
        var text = Text.Trim(note, 1000);
        if (text is null) return Task.FromResult(Fail(AfterSalesErrorCodes.ReasonRequired, "Describe what happened on site."));
        return MutateAsync(technicianUserId, visitId, async (visit, assignment, request, now, token) =>
        {
            if (assignment?.Status != AssignmentStatuses.Accepted || !VisitStatuses.IsOpen(visit.Status)) return Bad("Only an accepted, open visit can be reported.");
            if (now < visit.StartsAt - EarlyStart) return Bad("Report absence on site, at the appointment time.");
            visit.Status = VisitStatuses.CustomerAbsent;
            visit.Report = text;
            visit.ReportedAt = now;
            assignment.Status = AssignmentStatuses.Completed;
            assignment.ClosedAt = now;
            AfterSalesWorkflow.Move(data, request, StatusBefore(visit, request), technicianUserId, $"customer absent: {text}", now);
            AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Admin, token), "VISIT_MISSED",
                $"{request.RequestNumber}: the customer was absent; plan another visit.", now, request.Id);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    // ================================================================== helpers

    /// <summary>
    /// A legacy item (recorded before structured diagnosis, authorized or done) under which the device may still be swapped as before 2026-12-18: a free
    /// warranty decision (a warranty replacement), or a PAID quotation whose line for the item sold the device (a whole-device catalog component, or Sales
    /// parts amounts) — new versions can no longer price either, so only historical sales qualify.
    /// </summary>
    private static bool LegacyReplacement(ServiceItem item, IReadOnlyList<ServiceQuotation> paid)
        => item.DiagnosisState is null && item.Status is ItemStatuses.Authorized or ItemStatuses.Done
           && (!ItemCoverages.NeedsQuotation(item) && item.Coverage != ItemCoverages.Pending
               || paid.Any(q => q.Id == item.QuotationId && ServiceQuotationHandlers.StoredQuotationLines.Parse(q).SoldDevice(item.Id)));

    /// <summary>A reported structured REPLACEMENT item whose device is not replaced (the <c>details.items</c> of <c>AFTER_SALES_REPLACEMENT_DEVICE_REQUIRED</c>).</summary>
    public sealed record MissingReplacementDevice(Guid ItemId, Guid AssetId, string? SerialNumber);

    /// <summary>
    /// The reported structured REPLACEMENT items (2026-12-22) whose device is not replaced, and those whose device came back repaired from off site.
    /// A device is replaced when this report submits a replacement for that exact device (validated by <see cref="AddReplacementsAsync"/>: approved
    /// method, ownership, catalog compatibility, serial uniqueness and units), or a replacement of this request already points at it: registered on site
    /// by an earlier report (a rework visit after a dispute), or at the verified off-site return of a manufacturer replacement. (A replacement is activated
    /// only at the customer's acceptance, which closes the request, so no later report of the same request sees it re-linked to a lot's split unit.) A
    /// device the off-site repair returned REPAIRED and that was reinstalled needs no replacement.
    /// Items recorded before structured diagnosis keep their previous rule.
    /// </summary>
    private async Task<(List<MissingReplacementDevice> Missing, HashSet<Guid> RepairedOffSite)> ReplacementCompletionAsync(ServiceRequest request,
        IReadOnlyList<ServiceItem> items, IReadOnlyList<ItemResultInput> results, IReadOnlyList<ReplacementInput> replacements,
        IReadOnlyList<EquipmentPickupReceipt> receipts, CancellationToken token)
    {
        var swaps = items.Where(i => results.Any(r => r.ItemId == i.Id) && i.DiagnosisState is not null && i.RepairMethod == RepairMethods.Replacement
                                     && i.AssetId is not null && replacements.All(r => r.ReplacedAssetId != i.AssetId)).ToList();
        if (swaps.Count == 0) return ([], []);
        var assets = await data.ListAssetsAsync(request.ProjectId, false, token);
        var pickups = await data.ListPickupItemsAsync(receipts.Select(r => r.Id).ToList(), false, token);
        var missing = new List<MissingReplacementDevice>();
        var repairedOffSite = new HashSet<Guid>();
        foreach (var item in swaps)
        {
            var original = assets.FirstOrDefault(a => a.Id == item.AssetId);
            if (assets.Any(a => a.ServiceRequestId == request.Id && a.ReplacesAssetId == item.AssetId
                                && a.Status is InstalledAssetStatuses.PendingAcceptance or InstalledAssetStatuses.Active))
                continue;
            if (pickups.Any(p => p.ServiceItemId == item.Id && p.AssetId == item.AssetId && p.Status == PickupItemStatuses.Returned
                                 && p.RepairOutcome == OffSiteRepairOutcomes.Repaired && p.ReinstalledAt is not null))
            {
                repairedOffSite.Add(item.Id);
                continue;
            }
            missing.Add(new MissingReplacementDevice(item.Id, item.AssetId!.Value, original?.SerialNumber));
        }
        return (missing, repairedOffSite);
    }

    private async Task<OperationResult<bool>?> AddReplacementsAsync(ServiceRequest request, IReadOnlyList<ReplacementInput> replacements, Guid technicianUserId,
        DateTimeOffset now, CancellationToken token)
    {
        // Several devices (e.g. serialized panels) may be replaced in one report: serials are unique in the batch too, and a device is never replaced
        // more times than its units (already pending replacements of earlier reports included).
        // Concurrent reports replacing the same device serialise on the installation's contract row (the pending-replacement count is read under it).
        if (replacements.Count > 0 && await data.GetInstallationAsync(request.ProjectId, token) is { } installation)
            await data.LockContractAsync(installation.ContractId, token);
        var projectAssets = replacements.Count == 0 ? [] : await data.ListAssetsAsync(request.ProjectId, false, token);
        var requestItems = replacements.Count == 0 ? [] : await data.ListItemsAsync(request.Id, false, token);
        var batchSerials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchUnits = new Dictionary<Guid, int>();
        foreach (var input in replacements)
        {
            var old = await data.FindAssetAsync(input.ReplacedAssetId, false, token);
            if (old is null || old.ProjectId != request.ProjectId || old.Status != InstalledAssetStatuses.Active)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.AssetNotFound, "The replaced asset is not an active asset of this installation.");
            // A device that is off site is replaced only through its verified return (Manager-approved manufacturer replacement), never here.
            if ((await data.ListActivePickupItemsForAssetsAsync([old.Id], token)).Count > 0)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.EquipmentOffSite, "This device is in an off-site repair: its replacement is verified when it is returned.");
            var manufacturer = Text.Trim(input.Manufacturer, 100);
            var model = Text.Trim(input.Model, 100);
            var serial = Text.Trim(input.SerialNumber, 100);
            var specifications = Text.Trim(input.Specifications, 500);
            // Warranty / purchased replacement of a structured item (2026-12-14): a catalog product of the same equipment type; manufacturer and model are the
            // catalog product's. Items recorded before structured diagnosis keep the previous free-text registration.
            var replacingItem = requestItems.FirstOrDefault(i => i.AssetId == old.Id && i.RepairMethod == RepairMethods.Replacement && i.DiagnosisState is not null);
            var purchased = replacingItem is not null && ItemCoverages.NeedsQuotation(replacingItem.Coverage);
            ReplacementProduct? product = null;
            if (replacingItem is not null && (!purchased || input.ProductId is not null))
            {
                var (validated, incompatible) = await ReplacementEquipment.ValidateAsync(data, old, input.ProductId, manufacturer, model, freeReplacement: !purchased, token);
                if (incompatible is not null) return incompatible;
                product = validated!;
                manufacturer = product.Manufacturer;
                model = product.Model;
            }
            if (manufacturer is null || model is null || serial is null)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, "A replacement needs manufacturer, model and serial number.");
            var units = batchUnits[old.Id] = batchUnits.GetValueOrDefault(old.Id) + 1;
            var pending = projectAssets.Count(a => a.ReplacesAssetId == old.Id && a.Status == InstalledAssetStatuses.PendingAcceptance);
            if (pending + units > old.Quantity)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed,
                    $"{old.SerialNumber ?? old.Model} already has a replacement waiting for the customer's acceptance; it cannot be replaced again.");
            if (!batchSerials.Add($"{manufacturer}\u0001{serial}"))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.DuplicateSerial, $"Serial {serial} of {manufacturer} is listed twice in this report.");
            if (await data.SerialExistsAsync(manufacturer, serial, null, token) || await data.IsReplacementSerialApprovedAsync(manufacturer, serial, token))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.DuplicateSerial, $"Serial {serial} of {manufacturer} is already registered or approved for another device.");
            // Warranty replacement (the item's coverage is a warranty) keeps the original's remaining warranty; a PURCHASED one (chargeable / disaster-supported
            // structured item) gets the sold product's agreed commitment or stays unknown — never the old device's warranty.
            var newAssetId = Guid.NewGuid();
            var purchasedWarranty = purchased && input.ProductId is { } soldProduct && diagnosis is not null
                ? await diagnosis.SnapshotReplacementProductAsync(request, newAssetId, soldProduct, old.AssetType, now, token) : null;
            if (purchased && purchasedWarranty is null)
                AfterSalesHistory.Record(data, EventSubjects.Asset, newAssetId, "REPLACEMENT_WARRANTY_NOT_DETERMINED", technicianUserId,
                    "purchased replacement without an agreed product warranty policy: no warranty is assumed", now);
            data.Add(new InstalledAsset
            {
                Id = newAssetId, ProjectId = request.ProjectId, AssetType = old.AssetType, ProductId = product?.ProductId ?? (purchased ? input.ProductId : null), Manufacturer = manufacturer, Model = model,
                SerialNumber = serial, PositionCode = old.PositionCode, Status = InstalledAssetStatuses.PendingAcceptance, ReplacesAssetId = old.Id,
                // The replacement is registered by the technician who installed it, not by the original installer.
                ServiceRequestId = request.Id, Specifications = specifications, RegisteredByUserId = technicianUserId, RegisteredAt = now,
                // Owner rule 2026-12-08: a replacement continues the original's remaining warranty (same end); unknown stays unknown.
                WarrantyMonths = purchased ? purchasedWarranty?.DurationMonths : old.WarrantyMonths,
                WarrantySource = purchased ? (purchasedWarranty is null ? null : EquipmentWarrantySources.CatalogProduct) : old.WarrantySource,
                WarrantyStartsAt = purchased ? null : old.WarrantyStartsAt, WarrantyEndsAt = purchased ? null : old.WarrantyEndsAt,
                // Original lineage for a warranty replacement (same contractual line); the purchased device's own snapshot otherwise.
                ContractWarrantyItemId = purchased ? purchasedWarranty?.Id : old.ContractWarrantyItemId,
                // WARRANTY replacement of a structured item keeps the original's warranty and extension; PURCHASED does not; legacy stays unknown (null).
                ReplacementFunding = purchased ? ReplacementFundings.Purchased : replacingItem is not null ? ReplacementFundings.Warranty : null,
            });
            AfterSalesHistory.Record(data, EventSubjects.Asset, old.Id, "ASSET_REPLACEMENT_RECORDED", technicianUserId,
                $"{old.SerialNumber ?? $"one of {old.Quantity} {old.AssetType} units without serial"} → {serial} ({request.RequestNumber})"
                + (product is null ? "" : $"; catalog {product.Sku}{(product.SameProductAsOriginal ? ", same product" : ", DIFFERENT product of the same type")}"), now);
        }
        return null;
    }

    /// <summary>Structured diagnosis of a new item (registered fault code or unresolved observation, evaluated by the backend).</summary>
    private async Task<OperationResult<bool>?> StructuredDiagnosisAsync(ServiceRequest request, ServiceItem item, IReadOnlyList<InstalledAsset> assets,
        DiagnosedItemInput input, CancellationToken token)
        => diagnosis is null ? null
            : await diagnosis.ApplyDiagnosisAsync(request, item, assets, input.FaultCode, input.Unresolved, input.ObservedCondition, input.Cause, input.RepairMethod, token);

    /// <summary>An unlisted fault: the Managers classify it technically and the Admins register the fault code (the item stays undecided meanwhile).</summary>
    private async Task NotifyUnresolvedAsync(ServiceRequest request, IReadOnlyList<DiagnosedItemInput> items, DateTimeOffset now, CancellationToken token)
    {
        if (diagnosis is null || !items.Any(i => i.Unresolved)) return;
        var recipients = (await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Manager, token)).Concat(await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Admin, token)).Distinct();
        AfterSalesHistory.NotifyAll(data, recipients, "UNLISTED_FAULT_REPORTED",
            $"{request.RequestNumber}: a fault outside the diagnostic catalog was reported; classify it and register the fault code.", now, request.Id);
    }

    /// <summary>The diagnosis service (a local "diagnosis" text shadows the primary-constructor parameter in some handlers).</summary>
    private WarrantyDiagnosisService? diagnosisService => diagnosis;

    private static ServiceItem NewItem(Guid requestId, DiagnosedItemInput input, string description, string diagnosis, Guid technicianUserId, bool supplementary, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(), RequestId = requestId, AssetId = input.AssetId, Description = description, Diagnosis = diagnosis,
            RequiredParts = Text.Trim(input.RequiredParts, 1000), Coverage = ItemCoverages.Pending, Status = ItemStatuses.Open, IsSupplementary = supplementary,
            ReportedByUserId = technicianUserId, CreatedAt = now, UpdatedAt = now,
        };

    private static void CloseVisit(ServiceVisit visit, InstallationAssignment? assignment, string report, DateTimeOffset now)
    {
        visit.Status = VisitStatuses.Reported;
        visit.Report = report;
        visit.ReportedAt = now;
        visit.UpdatedAt = now;
        if (assignment is null) return;
        assignment.Status = AssignmentStatuses.Completed;
        assignment.ClosedAt = now;
    }

    /// <summary>The status a request waits in for this kind of visit (used when a visit is declined or missed).</summary>
    private static string StatusBefore(ServiceVisit visit, ServiceRequest request) => visit.Purpose switch
    {
        VisitPurposes.Inspection => ServiceRequestStatuses.Submitted,
        VisitPurposes.Rework => ServiceRequestStatuses.ReworkRequired,
        _ => ServiceRequestStatuses.ReadyForWork,
    };

    private async Task<bool> HasEvidenceAsync(Guid requestId, Guid visitId, CancellationToken token)
        => (await data.ListEvidenceAsync(requestId, token)).Any(e => e.VisitId == visitId);

    private async Task<OperationResult<TechnicianVisitView>> MutateAsync(Guid technicianUserId, Guid visitId,
        Func<ServiceVisit, InstallationAssignment?, ServiceRequest, DateTimeOffset, CancellationToken, Task<OperationResult<bool>>> change, CancellationToken cancellationToken)
    {
        try
        {
            var result = await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                var visit = await data.FindVisitAsync(visitId, true, token);
                if (visit is null || visit.TechnicianUserId != technicianUserId)
                    return (OperationResult<bool>.Fail(AfterSalesErrorCodes.VisitNotFound, "Visit was not found."), false);
                await data.LockTechniciansAsync([technicianUserId], token);
                var assignment = await data.FindCurrentAssignmentAsync(visitId, true, token);
                var request = (await data.FindRequestAsync(visit.RequestId, true, token))!;
                var now = time.GetUtcNow();
                var outcome = await change(visit, assignment, request, now, token);
                if (!outcome.Succeeded) return (outcome, false);
                visit.UpdatedAt = now;
                await data.SaveChangesAsync(token);
                return (outcome, true);
            }, cancellationToken);
            return result.Succeeded ? await GetAsync(technicianUserId, visitId, cancellationToken) : result.As<TechnicianVisitView>();
        }
        catch (PersistenceConflictException ex) when (ex.Kind == PersistenceConflictException.UniqueViolation)
        {
            return Fail(AfterSalesErrorCodes.DuplicateSerial, "A serial number or photo is already registered.");
        }
        catch (PersistenceConflictException)
        {
            return Fail(AfterSalesErrorCodes.StaleRevision, "The request changed meanwhile. Reload and try again.");
        }
    }

    private async Task<TechnicianVisitView> ViewAsync(ServiceVisit visit, CancellationToken token)
    {
        var request = (await data.FindRequestAsync(visit.RequestId, false, token))!;
        var assignment = await data.FindCurrentAssignmentAsync(visit.Id, false, token);
        var zone = calendar.TimeZone;
        return new TechnicianVisitView(visit.Id, request.Id, request.RequestNumber, request.Kind, visit.Purpose, visit.Status, assignment?.Status,
            TimeZoneInfo.ConvertTime(visit.StartsAt, zone), TimeZoneInfo.ConvertTime(visit.EndsAt, zone), visit.CustomerConfirmationRequired, visit.CustomerConfirmedAt,
            await data.GetSiteAddressAsync(request.PropertySiteId, token), request.Description,
            (await data.ListItemsAsync(request.Id, false, token)).Select(AfterSalesViews.Item).ToList(),
            (await data.ListAssetsAsync(request.ProjectId, false, token)).Select(AfterSalesViews.Asset).ToList(),
            VisitStatuses.IsWaitingOnSite(visit),
            (await data.ListEvidenceAsync(request.Id, token))
                .Select(e => new ServiceEvidenceView(e.Id, e.VisitId, e.FileId, e.Caption, TimeZoneInfo.ConvertTime(e.AddedAt, zone))).ToList());
    }

    private static OperationResult<bool> Bad(string message) => OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, message);
    private static OperationResult<TechnicianVisitView> Fail(string code, string message) => OperationResult<TechnicianVisitView>.Fail(code, message);
    private static OperationResult<TechnicianVisitView> NotFound() => Fail(AfterSalesErrorCodes.VisitNotFound, "Visit was not found.");
}
