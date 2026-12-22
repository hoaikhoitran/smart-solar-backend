using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Scheduling.Domain;

namespace SmartSolar.Modules.AfterSales;

/// <summary>The technician's record of a damaged device found on site: the device by its serial, the diagnosed item, its physical condition, the cause and the visit's photos.</summary>
/// <param name="EvidenceIds">Service evidence rows of THIS visit (photos already added with the visit evidence endpoint), 1 to 10.</param>
public sealed record DamagedDeviceInput(string? SerialNumber, Guid? ItemId, string? PhysicalCondition, string? Reason, IReadOnlyList<Guid>? EvidenceIds);

/// <summary>
/// The customer agreed to buy a new device for this damaged one (<paramref name="CustomerAgreed"/> must be true). <paramref name="ChangesRequired"/>
/// (mandatory since 2026-12-21): the technician's statement from the diagnosis — <c>[]</c> when the replacement needs no structural, electrical or
/// configuration change (the original installation's survey is then reused); any of STRUCTURAL / ELECTRICAL / CONFIGURATION means a new installation
/// survey is needed and nothing is opened.
/// </summary>
public sealed record OnSiteReplacementPurchaseInput(Guid? ItemId, bool CustomerAgreed, string? Note, IReadOnlyList<string>? ChangesRequired = null);

/// <summary>The customer declined (or postponed) the replacement purchase offered on site: recorded with the reason; the device stays damaged.</summary>
public sealed record ReplacementPurchaseDeclineInput(Guid? ItemId, string? Reason);

/// <summary>What the technician can do next for a damaged device (derived from the diagnosis, the automatic entitlement and the device's state).</summary>
public static class DamagedDeviceActions
{
    /// <summary>Record the damaged condition (serial, condition, cause, photos).</summary>
    public const string RecordDamage = "RECORD_DAMAGE";
    /// <summary>Classify the fault with a registered code (unresolved / correction requested).</summary>
    public const string CompleteDiagnosis = "COMPLETE_DIAGNOSIS";
    /// <summary>The automatic warranty / disaster entitlement waits for missing facts: supply them (nothing is sold meanwhile).</summary>
    public const string SupplyEntitlementFacts = "SUPPLY_ENTITLEMENT_FACTS";
    /// <summary>The proposed method is a repair: the existing repair workflow (on site or off site).</summary>
    public const string Repair = "REPAIR";
    /// <summary>A warranty covers it: the existing free replacement / warranty workflow.</summary>
    public const string FreeReplacement = "FREE_REPLACEMENT";
    /// <summary>DEPRECATED (2026-12-18, never returned): disaster protection no longer supports a replacement; kept so older clients still parse it.</summary>
    public const string DisasterSupportedWork = "DISASTER_SUPPORTED_WORK";
    /// <summary>The item is already quoted / paid / done through the after-sales quotation of the request.</summary>
    public const string AfterSalesQuotation = "AFTER_SALES_QUOTATION";
    /// <summary>Replacement necessary, no free replacement and no disaster support: offer a new device (REPLACEMENT_PURCHASE, new contract).</summary>
    public const string OfferReplacementPurchase = "OFFER_REPLACEMENT_PURCHASE";
    /// <summary>
    /// A replacement purchase is open: continue it through Flow 2 (quotation → new contract → 30/70 → installation → acceptance). A purchase opened before
    /// 2026-12-21 whose survey still waits (<see cref="ReplacementPurchaseFact.AwaitsSurvey"/>) is first completed from the original survey on its appointment.
    /// </summary>
    public const string ContinuePurchase = "CONTINUE_PURCHASE";
    /// <summary>The device was replaced (history).</summary>
    public const string Replaced = "REPLACED";
    /// <summary>Nothing can be done on this device here (off site, waiting for another replacement's acceptance, not serialised…).</summary>
    public const string None = "NONE";
}

/// <summary>
/// A damaged / non-operational device of the visit's installation: identity, lifecycle status (ACTIVE / PENDING_ACCEPTANCE / REPLACED) separate from the technical
/// condition (<see cref="NonOperationalSince"/>), the diagnosed item and its automatic entitlement, the next action, why a purchase is not possible
/// (<see cref="PurchaseBlockerCode"/>) and the latest replacement purchase of the device.
/// </summary>
public sealed record DamagedDeviceView(Guid AssetId, string AssetType, string Manufacturer, string Model, string? SerialNumber, string Status,
    DateTimeOffset? NonOperationalSince, string? NonOperationalReason, Guid? ItemId, string? FaultCode, string? DiagnosisState, string? RepairMethod, string? Coverage,
    string? ItemStatus, string? ReplacementEligibilityResult, string NextAction, string? PurchaseBlockerCode, string? PurchaseBlocker,
    ReplacementPurchaseFact? ReplacementPurchase);

/// <summary>
/// The paid replacement purchase opened on site (no pickup): a REPLACEMENT_PURCHASE survey request, COMPLETED at once with its own survey report
/// (<see cref="SurveyReportId"/>) that reuses the original installation's survey (2026-12-21: no survey appointment, no new site survey). Next: the existing
/// Flow 2 with <see cref="SurveyRequestId"/> (quotation cart → on-site decision → new 30/70 contract → signatures → deposit → installation → acceptance →
/// balance). <see cref="AppointmentId"/> is set only for a purchase opened before 2026-12-21 (returned by the idempotent call).
/// </summary>
public sealed record OnSiteReplacementPurchaseView(Guid SurveyRequestId, Guid? AppointmentId, bool Created, Guid OriginServiceRequestId, Guid OriginServiceItemId,
    Guid OriginalAssetId, string OriginalSerialNumber, Guid OriginalContractId, Guid PropertySiteId, string RequestStatus, Guid? SurveyReportId = null,
    string? SurveyRequestStatus = null);

/// <summary>Opens a replacement purchase (Flow 2) for one original device — shared by the off-site (pickup) and on-site origins. Runs in the caller's transaction.</summary>
public static class ReplacementPurchaseOpening
{
    /// <summary>
    /// Opens the purchase when the original installation's survey can be reused and the technician stated that the replacement needs no structural,
    /// electrical or configuration change (<paramref name="changesRequired"/> empty). Otherwise nothing is written and the problem
    /// (<see cref="AfterSalesErrorCodes.ReplacementSurveyRequired"/>, with the reasons) is returned: the replacement then needs a new installation survey.
    /// Writes the REPLACEMENT_PURCHASE survey request in status Completed (saved first: the open-purchase unique indexes decide a concurrent second request
    /// before anything else is written), its COMPLETED report reusing the original survey (no appointment, no bill of materials) and the request, asset and
    /// report history. The original contract is never changed; the device stays as it is until the new installation is accepted.
    /// </summary>
    public static async Task<(PreSurvey.Entities.SurveyRequest? Survey, OnSiteSurveys.OnSiteSurveyReport? Report, OperationResult<bool>? Problem)> OpenAsync(
        IAfterSalesUnitOfWork data, Guid technicianUserId, ServiceRequest request, InstallationFacts installation, Guid assetId, string serialNumber, Guid? serviceItemId,
        Guid? pickupItemId, IReadOnlyList<string> changesRequired, string? note, string originLabel, DateTimeOffset now, CancellationToken token)
    {
        var original = await data.GetOriginalSurveyAsync(assetId, token);
        var (reasons, missing) = OnSiteSurveys.ReplacementSurveyReuse.Evaluate(original.Report, original.Obstacles);
        var all = reasons.Concat(OnSiteSurveys.ReplacementSurveyReuse.ChangeReasons(changesRequired)).ToList();
        if (all.Count > 0)
            return (null, null, OperationResult<bool>.Fail(AfterSalesErrorCodes.ReplacementSurveyRequired,
                "The original installation's survey cannot be reused for this replacement: it needs a new installation survey (the customer submits a survey "
                + "request for the site). Nothing was opened; the device stays recorded damaged.",
                new { reasons = all, originalSurveyRequestId = original.SurveyRequestId, originalReportId = original.Report?.Id, missing }));

        var survey = new PreSurvey.Entities.SurveyRequest
        {
            Id = Guid.NewGuid(), PreSurveyId = null, PropertySiteId = request.PropertySiteId, Source = PreSurvey.Entities.SurveyRequestSources.ReplacementPurchase,
            Status = PreSurvey.Enums.SurveyRequestStatus.Completed, SubmittedAt = now,
            OriginServiceRequestId = request.Id, OriginPickupItemId = pickupItemId, OriginAssetId = assetId, OriginServiceItemId = serviceItemId,
        };
        data.Add(survey);
        await data.SaveChangesAsync(token);
        var source = original.Report!;
        var report = new OnSiteSurveys.OnSiteSurveyReport
        {
            Id = Guid.NewGuid(), SurveyRequestId = survey.Id, TechnicianUserId = technicianUserId, Status = OnSiteSurveys.OnSiteSurveyStatuses.Draft, CreatedAt = now,
        };
        var obstacles = OnSiteSurveys.ReplacementSurveyReuse.Apply(source, original.Obstacles, report, serialNumber, note, now);
        data.Add(report);
        foreach (var obstacle in obstacles) data.Add(obstacle);
        request.UpdatedAt = now;
        request.Revision++;
        var detail = OnSiteSurveys.ReplacementSurveyReuse.AuditDetail(report, source, original.SurveyRequestId, serialNumber, originLabel);
        AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "REPLACEMENT_PURCHASE_STARTED", technicianUserId,
            $"{originLabel}: {serialNumber} — new purchase survey request {survey.Id} (new contract; original contract {installation.ContractId} unchanged)", now);
        AfterSalesHistory.Record(data, EventSubjects.Asset, assetId, "REPLACEMENT_PURCHASE_STARTED", technicianUserId,
            $"survey request {survey.Id} (paid replacement under a new contract)", now);
        foreach (var (subject, id) in new[] { (EventSubjects.SurveyReport, report.Id), (EventSubjects.Asset, assetId), (EventSubjects.Request, request.Id) })
            AfterSalesHistory.Record(data, subject, id, OnSiteSurveys.ReplacementSurveyReuse.ReusedEvent, technicianUserId, detail, now);
        return (survey, report, null);
    }
}

/// <summary>
/// On-site damaged device and replacement purchase (2026-12-18). During the assigned technician's own started visit (inspection waiting on site, repair, rework
/// or one-time maintenance) the technician records a damaged device of the visit's installation by its serial, with the diagnosed item (diagnosed through the
/// existing item endpoints, which run the automatic warranty / disaster entitlement), the physical condition, the cause and the visit's photos. The device
/// becomes non-operational (technical condition) and stays ACTIVE (lifecycle): it keeps its warranty evaluation, repair and history. When replacement is
/// necessary and no warranty applies (disaster protection never subsidizes new equipment, 2026-12-18), the customer may buy a new device: the technician opens a
/// REPLACEMENT_PURCHASE (Flow 2, NEW contract) without any pickup, new fault request, survey booking or survey appointment — the original installation's
/// survey is reused (2026-12-21). Since 2026-12-21 the technician does not have to stay on site: after an inspection whose diagnosis was reported and the
/// visit closed (<c>stayOnSite = false</c>), the same technician records the damage with that visit's photos and opens (or records the refusal of) the
/// purchase; the completed visit itself is never changed or reopened. The original device becomes REPLACED only when the new installation is accepted; a
/// declined, withdrawn or unpaid purchase never restores the device to working condition.
/// </summary>
public sealed class OnSiteReplacementPurchaseHandlers(IAfterSalesUnitOfWork data, TimeProvider time, WarrantyDiagnosisService? diagnosis = null)
{
    public const int MaxEvidence = 10;

    // ================================================================== reads

    /// <summary>The damaged / diagnosed serialised devices of the visit's installation with their next action and purchase state.</summary>
    public async Task<OperationResult<IReadOnlyList<DamagedDeviceView>>> ListAsync(Guid technicianUserId, Guid visitId, CancellationToken cancellationToken)
    {
        var visit = await data.FindVisitAsync(visitId, false, cancellationToken);
        if (visit is null || visit.TechnicianUserId != technicianUserId)
            return OperationResult<IReadOnlyList<DamagedDeviceView>>.Fail(AfterSalesErrorCodes.VisitNotFound, "Visit was not found.");
        var request = (await data.FindRequestAsync(visit.RequestId, false, cancellationToken))!;
        return OperationResult<IReadOnlyList<DamagedDeviceView>>.Ok(await DevicesAsync(request, null, cancellationToken));
    }

    // ================================================================== technician actions

    /// <summary>
    /// Records the damaged / non-operational condition of a registered serialised device of the visit's installation (ACTIVE, not off site), for a diagnosed
    /// item of the request on that device (classified or unresolved), with the physical condition, the cause and 1–10 photos of this visit (also after the
    /// inspection was reported and closed, with the photos taken during it). The device stays
    /// ACTIVE and keeps every warranty and repair path; the record is audited. Repeating it updates the condition (each record is kept in the history).
    /// </summary>
    public async Task<OperationResult<DamagedDeviceView>> RecordDamageAsync(Guid technicianUserId, Guid visitId, DamagedDeviceInput input, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var serial = input.SerialNumber?.Trim();
        if (string.IsNullOrEmpty(serial) || serial.Length > 100) errors["serialNumber"] = ["The serial number read on the device (at most 100 characters)."];
        if (input.ItemId is null) errors["itemId"] = ["The diagnosed item of this device."];
        var condition = Text.Trim(input.PhysicalCondition, 500);
        if (condition is null) errors["physicalCondition"] = ["Describe the device's physical condition (at most 500 characters)."];
        var reason = Text.Trim(input.Reason, 1000);
        if (reason is null) errors["reason"] = ["Describe why the device is damaged / not operational (at most 1000 characters)."];
        var evidence = input.EvidenceIds?.Distinct().ToList() ?? [];
        if (evidence.Count is < 1 or > MaxEvidence) errors["evidenceIds"] = [$"1 to {MaxEvidence} photos of this visit."];
        if (errors.Count > 0) return Invalid<DamagedDeviceView>(errors);

        Guid assetId = Guid.Empty;
        ServiceRequest? request = null;
        var result = await RunAsync(async token =>
        {
            var (visit, open, problem) = await OpenVisitAsync(technicianUserId, visitId, token);
            if (problem is not null) return problem;
            request = open!;
            var assets = await data.ListAssetsAsync(request.ProjectId, true, token);
            var asset = assets.FirstOrDefault(a => a.SerialNumber is not null && string.Equals(a.SerialNumber.Trim(), serial, StringComparison.OrdinalIgnoreCase));
            // A serial of another installation (or not registered) is never processed here and nothing about it is returned.
            if (asset is null)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.AssetNotFound,
                    "This serial is not a registered device of this installation (a unit of a lot without serials is identified from its lot first).");
            assetId = asset.Id;
            if (asset.Status != InstalledAssetStatuses.Active) return Bad("Only an active installed device can be recorded as damaged (it was replaced or waits for acceptance).");
            var item = (await data.ListItemsAsync(request.Id, true, token)).FirstOrDefault(i => i.Id == input.ItemId);
            if (item is null || item.AssetId != asset.Id)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ItemNotFound, "No diagnosed item of this request is linked to this device.");
            if (item.DiagnosisState is not (DiagnosisStates.Classified or DiagnosisStates.Unresolved))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.DiagnosisUnresolved,
                    "Diagnose the device first with a registered fault code (or report the fault unresolved) through the item diagnosis.");
            if ((await data.ListActivePickupItemsForAssetsAsync([asset.Id], token)).Count > 0)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.EquipmentOffSite, "This device is in an off-site repair.");
            var visitEvidence = (await data.ListEvidenceAsync(request.Id, token)).Where(e => e.VisitId == visit!.Id).Select(e => e.Id).ToHashSet();
            if (evidence.Any(e => !visitEvidence.Contains(e)))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.EvidenceNotFound, "Use photos added to this visit (visit evidence).");

            var now = time.GetUtcNow();
            var first = asset.NonOperationalSince is null;
            asset.NonOperationalSince ??= now;
            asset.NonOperationalReason = Text.Trim($"Damaged ({request.RequestNumber}{(item.FaultCode is null ? "" : $", {item.FaultCode}")}): {condition}; cause: {reason}", 1000);
            request.UpdatedAt = now;
            request.Revision++;
            var detail = $"{asset.SerialNumber}: item {item.Id} ({item.FaultCode ?? item.DiagnosisState}); condition: {condition}; cause: {reason}; evidence {string.Join(",", evidence)}";
            AfterSalesHistory.Record(data, EventSubjects.Asset, asset.Id, first ? "ASSET_DAMAGE_RECORDED" : "ASSET_DAMAGE_UPDATED", technicianUserId, detail, now);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "DAMAGED_DEVICE_RECORDED", technicianUserId, detail, now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return result.Succeeded ? await DeviceViewAsync(request!, assetId, cancellationToken) : result.As<DamagedDeviceView>();
    }

    /// <summary>
    /// The customer agreed on site to buy a new device for the damaged one. Allowed only for a recorded damaged device whose diagnosed item is classified with
    /// the REPLACEMENT method, whose automatic entitlement is decided CHARGEABLE (no warranty, no partial warranty, no disaster support) and confirmed not
    /// entitled to a free replacement, and which is not already quoted / paid in the after-sales flow. Opens the REPLACEMENT_PURCHASE (Flow 2, new contract)
    /// with its survey reused from the original installation (no appointment) when that survey is reusable and the technician states no change is needed
    /// (otherwise <see cref="AfterSalesErrorCodes.ReplacementSurveyRequired"/> and nothing changes); the item is closed DECLINED in the after-sales request
    /// (never repaired, never sold twice) and the request takes its outcome. Allowed during the started visit or after the reported inspection.
    /// Idempotent: an open purchase of the device (any origin) is returned with <c>created = false</c>; a withdrawn / closed one may be followed by a new one.
    /// </summary>
    public async Task<OperationResult<OnSiteReplacementPurchaseView>> StartAsync(Guid technicianUserId, Guid visitId, Guid assetId, OnSiteReplacementPurchaseInput input,
        CancellationToken cancellationToken)
    {
        if (input.ItemId is null) return Invalid<OnSiteReplacementPurchaseView>(new() { ["itemId"] = ["The diagnosed item of this device."] });
        if (!input.CustomerAgreed)
            return Invalid<OnSiteReplacementPurchaseView>(new() { ["customerAgreed"] = ["Open the purchase only after the customer agreed (record a refusal with …/decline)."] });
        if (OnSiteSurveys.ReplacementSurveyReuse.ChangesProblem(input.ChangesRequired) is { } changes)
            return Invalid<OnSiteReplacementPurchaseView>(new() { ["changesRequired"] = [changes] });
        OnSiteReplacementPurchaseView? view = null;
        var result = await RunAsync(async token =>
        {
            var (visit, request, problem) = await OpenVisitAsync(technicianUserId, visitId, token, allowClosedRequest: true);
            if (problem is not null) return problem;
            var asset = await data.FindAssetAsync(assetId, true, token);
            if (asset is null || asset.ProjectId != request!.ProjectId)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.AssetNotFound, "The device is not a registered device of this installation.");
            var items = await data.ListItemsAsync(request.Id, true, token);
            var item = items.FirstOrDefault(i => i.Id == input.ItemId);
            if (item is null || item.AssetId != asset.Id)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ItemNotFound, "No diagnosed item of this request is linked to this device.");
            var installation = await data.GetInstallationAsync(request.ProjectId, token);
            if (installation is null) return Bad("The request has no installation.");

            // Idempotency: one open purchase per device, whatever its origin (on site or after an off-site repair).
            if ((await data.ListReplacementPurchasesForAssetsAsync([asset.Id], token)).FirstOrDefault(p => p.IsOpen) is { } existing)
            {
                view = new OnSiteReplacementPurchaseView(existing.SurveyRequestId, existing.AppointmentId, false, request.Id, item.Id, asset.Id,
                    asset.SerialNumber ?? "", installation.ContractId, request.PropertySiteId, request.Status, existing.SurveyReportId, existing.SurveyRequestStatus);
                return OperationResult<bool>.Fail(Noop, "already open");
            }
            // A retry after the purchase settled the request returns it (above); nothing new is opened from a closed request.
            if (IsReportedInspection(visit!) && ServiceRequestStatuses.IsFinal(request.Status)) return ClosedRequest();
            var offSite = (await data.ListActivePickupItemsForAssetsAsync([asset.Id], token)).Count > 0;
            var pendingReplacement = (await data.ListAssetsAsync(request.ProjectId, false, token))
                .Any(a => a.ReplacesAssetId == asset.Id && a.Status == InstalledAssetStatuses.PendingAcceptance);
            if (PurchaseBlocker(asset, item, offSite, pendingReplacement) is { } blocker) return OperationResult<bool>.Fail(blocker.Code, blocker.Message);
            // Authoritative re-check of the free replacement on the item's own contractual terms (stored on the item).
            if (diagnosis is not null)
            {
                var free = await diagnosis.FreeReplacementAsync(request, item, token);
                if (free.Entitled)
                    return OperationResult<bool>.Fail(AfterSalesErrorCodes.FreeReplacementApplicable,
                        $"The device is entitled to a free replacement ({free.Basis}): it is replaced through the warranty workflow, never sold.");
                if (free.Evaluation?.Result == Warranty.EligibilityResults.RequiresReview)
                    return OperationResult<bool>.Fail(AfterSalesErrorCodes.EntitlementUnresolved,
                        $"The free-replacement entitlement waits for missing facts: {string.Join("; ", free.Evaluation.MissingConditions)}.");
            }

            var now = time.GetUtcNow();
            var (survey, report, opening) = await ReplacementPurchaseOpening.OpenAsync(data, technicianUserId, request, installation, asset.Id, asset.SerialNumber!, item.Id,
                null, input.ChangesRequired!, input.Note, $"{(visit!.Status == VisitStatuses.Reported ? "reported inspection" : "on-site visit")} {visit.Id}, item {item.Id}",
                now, token);
            if (opening is not null) return opening;
            // The after-sales item ends here (not repaired, not quoted): the replacement is the new contract's purchase.
            item.Status = ItemStatuses.Declined;
            item.WorkResult = Text.Trim($"Not repaired: the customer buys a replacement device under a new contract (purchase survey request {survey!.Id})"
                                        + (Text.Trim(input.Note, 500) is { } note ? $"; {note}" : ""), 2000);
            item.UpdatedAt = now;
            // A partial warranty that covered only the labor of this replacement: the device is a commercial sale; its installation is priced by the new
            // contract (recorded, so the covered labor can be honoured by a Sales / Manager decision on the new quotation).
            if (ItemCoverages.PaysForNewDevice(item))
                AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "WARRANTY_LABOR_NOT_APPLIED", technicianUserId,
                    $"item {item.Id}: {item.Coverage} covered the labor of the replacement (payable: {item.ChargeableRemedies}); the device is bought under a new "
                    + $"contract (purchase survey request {survey.Id}), whose quotation prices the installation.", now);
            await SettleRequestAsync(request, visit, items, technicianUserId, "item replaced by a purchase under a new contract", now, token);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "REPLACEMENT_PURCHASE_OPENED",
                $"{request.RequestNumber}: đã mở yêu cầu mua thiết bị mới thay cho {asset.SerialNumber} (hợp đồng mới; hợp đồng hiện tại không thay đổi). "
                + "Không cần khảo sát lại: dùng biên bản khảo sát của hệ thống hiện hữu; kỹ thuật viên lập báo giá cho thiết bị mới.", now, request.Id);
            view = new OnSiteReplacementPurchaseView(survey.Id, null, true, request.Id, item.Id, asset.Id, asset.SerialNumber!, installation.ContractId,
                request.PropertySiteId, request.Status, report!.Id, survey.Status.ToString());
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        if (result.Succeeded || result.ErrorCode == Noop) return OperationResult<OnSiteReplacementPurchaseView>.Ok(view!);
        if (result.ErrorCode == AfterSalesErrorCodes.ReplacementPurchaseRace)
            // A concurrent request opened it first: return that one.
            return await StartAsync(technicianUserId, visitId, assetId, input, cancellationToken);
        return result.As<OnSiteReplacementPurchaseView>();
    }

    /// <summary>
    /// Records that the customer declined the replacement purchase offered on site (reason required). The device stays recorded damaged / non-operational
    /// with its diagnosis and entitlement. A paid replacement item (never quoted in the after-sales request) is closed DECLINED, unrepaired and uncharged.
    /// </summary>
    public async Task<OperationResult<DamagedDeviceView>> DeclineAsync(Guid technicianUserId, Guid visitId, Guid assetId, ReplacementPurchaseDeclineInput input,
        CancellationToken cancellationToken)
    {
        var reason = Text.Trim(input.Reason, 1000);
        if (reason is null) return OperationResult<DamagedDeviceView>.Fail(AfterSalesErrorCodes.ReasonRequired, "Record the customer's decision and the reason.");
        ServiceRequest? request = null;
        var result = await RunAsync(async token =>
        {
            var (visit, open, problem) = await OpenVisitAsync(technicianUserId, visitId, token);
            if (problem is not null) return problem;
            request = open!;
            var asset = await data.FindAssetAsync(assetId, false, token);
            if (asset is null || asset.ProjectId != request.ProjectId)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.AssetNotFound, "The device is not a registered device of this installation.");
            var items = await data.ListItemsAsync(request.Id, true, token);
            var item = items.FirstOrDefault(i => i.Id == input.ItemId);
            if (item is null || item.AssetId != asset.Id)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ItemNotFound, "No diagnosed item of this request is linked to this device.");
            if ((await data.ListReplacementPurchasesForAssetsAsync([asset.Id], token)).Any(p => p.IsOpen))
                return Bad("A replacement purchase of this device is open: the customer withdraws it through the purchase (survey request) instead.");
            var now = time.GetUtcNow();
            // A replacement the customer pays for is never quoted in the after-sales request (2026-12-18): the refused item is closed DECLINED (not repaired,
            // nothing charged) so the request can complete; a later request can still offer the purchase.
            if (ItemCoverages.AwaitsReplacementPurchase(item))
            {
                item.Status = ItemStatuses.Declined;
                item.WorkResult = Text.Trim($"Not repaired: the customer declined the replacement purchase ({reason})", 2000);
                item.UpdatedAt = now;
                request.CustomerDecisionReason = Text.Trim(reason, 1000);
                await SettleRequestAsync(request, visit!, items, technicianUserId, "replacement purchase declined", now, token);
            }
            AfterSalesHistory.Record(data, EventSubjects.Asset, asset.Id, "REPLACEMENT_PURCHASE_DECLINED", technicianUserId, $"item {item.Id}: {reason}", now);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "REPLACEMENT_PURCHASE_DECLINED", technicianUserId,
                $"{asset.SerialNumber}: item {item.Id}: {reason}", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return result.Succeeded ? await DeviceViewAsync(request!, assetId, cancellationToken) : result.As<DamagedDeviceView>();
    }

    // ================================================================== rules

    /// <summary>
    /// Why a paid replacement cannot be opened for this device and item (null = it can): identity and lifecycle, the recorded damage, a classified diagnosis
    /// with the REPLACEMENT method, a decided entitlement that leaves the new device payable — chargeable, a historical disaster-protection decision (bought at
    /// full price, 2026-12-18) or a partial warranty that covers only the labor — and no after-sales sale of the item.
    /// </summary>
    public static (string Code, string Message)? PurchaseBlocker(InstalledAsset asset, ServiceItem? item, bool offSite, bool pendingReplacement)
    {
        if (asset.Status != InstalledAssetStatuses.Active)
            return (AfterSalesErrorCodes.InvalidState, "The device is not an active installed device (it was replaced or waits for acceptance).");
        if (asset.SerialNumber is null || asset.Quantity != 1)
            return (AfterSalesErrorCodes.AssetNotSerialised, "Identify the unit from its lot by its serial first.");
        if (offSite) return (AfterSalesErrorCodes.EquipmentOffSite, "The device is in an off-site repair: its replacement is handled when it is returned.");
        if (pendingReplacement) return (AfterSalesErrorCodes.InvalidState, "A replacement of this device already waits for the customer's acceptance.");
        if (item is null) return (AfterSalesErrorCodes.ItemNotFound, "Diagnose the device first.");
        if (asset.NonOperationalSince is null) return (AfterSalesErrorCodes.DamageNotRecorded, "Record the device's damaged condition first.");
        if (item.DiagnosisState != DiagnosisStates.Classified)
            return (AfterSalesErrorCodes.DiagnosisUnresolved, "Classify the fault with a registered fault code first.");
        if (item.RepairMethod != RepairMethods.Replacement)
            return (AfterSalesErrorCodes.RepairPossible,
                $"The proposed method is {item.RepairMethod ?? "not set"}: repair it through the existing workflow, or re-diagnose with REPLACEMENT when it cannot be repaired.");
        if (item.Coverage == ItemCoverages.Pending)
            return (AfterSalesErrorCodes.EntitlementUnresolved, "The warranty / disaster entitlement is not decided yet: supply the missing facts first.");
        // A warranty that replaces the device free (possibly with payable labor) follows the warranty workflow; a partial warranty that leaves the device
        // itself payable (2026-12-18, ItemCoverages.PaysForNewDevice) is a commercial sale and is bought here.
        if ((OffSiteLabels.IsWarranty(item.Coverage) || item.Coverage == ItemCoverages.WarrantyExtension || !string.IsNullOrEmpty(item.ChargeableRemedies))
            && !ItemCoverages.IsReplacementSale(item))
            return (AfterSalesErrorCodes.FreeReplacementApplicable, $"Covered by {item.Coverage}: the replacement follows the warranty workflow, never a purchase.");
        // 2026-12-18: disaster protection never subsidizes new equipment — a (historical) DISASTER_PROTECTION replacement is bought at full price like a
        // chargeable one; the claim's support stays available for repair costs.
        if (item.Status is ItemStatuses.Quoted or ItemStatuses.Authorized or ItemStatuses.Done)
            return (AfterSalesErrorCodes.ReplacementPurchaseExists, "This item is already quoted, paid or done in the after-sales request: it is completed there, never sold twice.");
        return null;
    }

    private static string NextAction(InstalledAsset asset, (string Code, string Message)? blocker, ReplacementPurchaseFact? purchase)
    {
        if (asset.Status == InstalledAssetStatuses.Replaced) return DamagedDeviceActions.Replaced;
        if (purchase?.IsOpen == true) return DamagedDeviceActions.ContinuePurchase;
        return blocker?.Code switch
        {
            null => DamagedDeviceActions.OfferReplacementPurchase,
            AfterSalesErrorCodes.DamageNotRecorded => DamagedDeviceActions.RecordDamage,
            AfterSalesErrorCodes.DiagnosisUnresolved => DamagedDeviceActions.CompleteDiagnosis,
            AfterSalesErrorCodes.EntitlementUnresolved => DamagedDeviceActions.SupplyEntitlementFacts,
            AfterSalesErrorCodes.RepairPossible => DamagedDeviceActions.Repair,
            AfterSalesErrorCodes.FreeReplacementApplicable => DamagedDeviceActions.FreeReplacement,
            AfterSalesErrorCodes.ReplacementPurchaseExists => DamagedDeviceActions.AfterSalesQuotation,
            _ => DamagedDeviceActions.None,
        };
    }

    /// <summary>
    /// After an item left the after-sales flow for a purchase: a request that is not being worked on site takes its next status; when every item ended this
    /// way (all declined, one for a purchase) the request closes NOT_COMPLETED with the REPLACEMENT_PURCHASE outcome (never cancelled, never "repaired"), and an
    /// inspection still waiting on site is closed as reported. A request IN_PROGRESS keeps its status until the work report.
    /// </summary>
    private async Task SettleRequestAsync(ServiceRequest request, ServiceVisit visit, IReadOnlyList<ServiceItem> items, Guid actorUserId, string note,
        DateTimeOffset now, CancellationToken token)
    {
        if (request.Status is ServiceRequestStatuses.InProgress or ServiceRequestStatuses.Scheduled) return;
        var next = AfterSalesWorkflow.NextStatus(items);
        if (next != ServiceRequestStatuses.Cancelled)
        {
            AfterSalesWorkflow.Move(data, request, next, actorUserId, note, now);
            return;
        }
        // Every item ended without work: NOT_COMPLETED / REPLACEMENT_PURCHASE when one of them is bought under a new contract (saved first, so the new
        // purchase is visible), otherwise CANCELLED (the customer refused every paid work, as for a rejected quotation).
        await data.SaveChangesAsync(token);
        if ((await data.ListReplacementPurchasesForItemsAsync(items.Select(i => i.Id).ToList(), token)).Count > 0)
        {
            request.Outcome = ServiceOutcomes.ReplacementPurchase;
            request.CompletedAt = now;
            AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.NotCompleted, actorUserId, "every item is replaced by a purchase under a new contract", now);
        }
        else
        {
            request.CancelledAt = now;
            request.CancellationReason = request.CustomerDecisionReason ?? note;
            AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.Cancelled, actorUserId, note, now);
        }
        await AfterSalesWorkflow.CloseTasksAsync(data, request.Id, now, token);
        if (VisitStatuses.IsWaitingOnSite(visit))
            TechnicianServiceHandlers.CloseOnSiteWait(data, visit, await data.FindCurrentAssignmentAsync(visit.Id, true, token), request, actorUserId, note, now);
    }

    // ================================================================== helpers

    /// <summary>
    /// The technician's own visit where a damaged device can be handled: an accepted, started visit (any purpose; an inspection once its diagnosis is
    /// reported and it waits on site), or (2026-12-21) the technician's inspection whose diagnosis was reported and the visit closed, while its request is
    /// not closed — the completed visit is only read, never reopened or changed.
    /// </summary>
    /// <param name="allowClosedRequest">The caller refuses a closed request itself after its idempotent read (a retried purchase start).</param>
    private async Task<(ServiceVisit? Visit, ServiceRequest? Request, OperationResult<bool>? Problem)> OpenVisitAsync(Guid technicianUserId, Guid visitId, CancellationToken token,
        bool allowClosedRequest = false)
    {
        var visit = await data.FindVisitAsync(visitId, true, token);
        if (visit is null || visit.TechnicianUserId != technicianUserId) return (null, null, OperationResult<bool>.Fail(AfterSalesErrorCodes.VisitNotFound, "Visit was not found."));
        await data.LockTechniciansAsync([technicianUserId], token);
        var request = (await data.FindRequestAsync(visit.RequestId, true, token))!;
        if (IsReportedInspection(visit))
            return ServiceRequestStatuses.IsFinal(request.Status) && !allowClosedRequest ? (null, null, ClosedRequest()) : (visit, request, null);
        var assignment = await data.FindCurrentAssignmentAsync(visitId, false, token);
        if (assignment?.Status != AssignmentStatuses.Accepted || visit.Status != VisitStatuses.InProgress
            || visit.Purpose == VisitPurposes.Inspection && !VisitStatuses.IsWaitingOnSite(visit))
            return (null, null, Bad("Damaged devices are handled during your started visit, or after your inspection once its diagnosis is reported."));
        return (visit, request, null);
    }

    private static OperationResult<bool> ClosedRequest() => Bad("The request is closed: its devices are no longer handled from this inspection.");

    /// <summary>An inspection whose diagnosis was reported and whose visit was closed (the technician did not stay on site, or the wait ended).</summary>
    private static bool IsReportedInspection(ServiceVisit visit)
        => visit.Purpose == VisitPurposes.Inspection && visit.Status == VisitStatuses.Reported && visit.Report is not null;

    private async Task<OperationResult<DamagedDeviceView>> DeviceViewAsync(ServiceRequest request, Guid assetId, CancellationToken token)
        => (await DevicesAsync(request, assetId, token)).FirstOrDefault() is { } view
            ? OperationResult<DamagedDeviceView>.Ok(view)
            : OperationResult<DamagedDeviceView>.Fail(AfterSalesErrorCodes.AssetNotFound, "Device was not found.");

    /// <summary>Serialised devices of the request's installation that are damaged or diagnosed in this request (or just <paramref name="onlyAssetId"/>).</summary>
    private async Task<IReadOnlyList<DamagedDeviceView>> DevicesAsync(ServiceRequest request, Guid? onlyAssetId, CancellationToken token)
    {
        var assets = await data.ListAssetsAsync(request.ProjectId, false, token);
        var items = await data.ListItemsAsync(request.Id, false, token);
        var devices = assets.Where(a => onlyAssetId is null ? a.SerialNumber is not null && (a.NonOperationalSince is not null || items.Any(i => i.AssetId == a.Id))
                : a.Id == onlyAssetId).ToList();
        if (devices.Count == 0) return [];
        var ids = devices.Select(a => a.Id).ToList();
        var purchases = (await data.ListReplacementPurchasesForAssetsAsync(ids, token)).Where(p => p.AssetId is not null)
            .GroupBy(p => p.AssetId!.Value).ToDictionary(g => g.Key, g => g.First());
        var offSite = (await data.ListActivePickupItemsForAssetsAsync(ids, token)).Select(p => p.AssetId).ToHashSet();
        return devices.Select(a =>
        {
            // The device's latest item of this request (the one a purchase or the damage record refers to).
            var item = items.Where(i => i.AssetId == a.Id).OrderByDescending(i => i.CreatedAt).FirstOrDefault();
            var purchase = purchases.GetValueOrDefault(a.Id);
            var blocker = PurchaseBlocker(a, item, offSite.Contains(a.Id), assets.Any(x => x.ReplacesAssetId == a.Id && x.Status == InstalledAssetStatuses.PendingAcceptance));
            return new DamagedDeviceView(a.Id, a.AssetType, a.Manufacturer, a.Model, a.SerialNumber, a.Status, a.NonOperationalSince, a.NonOperationalReason, item?.Id,
                item?.FaultCode, item?.DiagnosisState, item?.RepairMethod, item?.Coverage, item?.Status, item?.ReplacementEligibilityResult, NextAction(a, blocker, purchase),
                purchase?.IsOpen == true ? null : blocker?.Code, purchase?.IsOpen == true ? null : blocker?.Message, purchase);
        }).ToList();
    }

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
            return (ex.Constraint ?? "").Contains("open_replacement_purchase", StringComparison.OrdinalIgnoreCase)
                ? OperationResult<bool>.Fail(AfterSalesErrorCodes.ReplacementPurchaseRace, "A replacement purchase of this device was opened meanwhile.")
                : OperationResult<bool>.Fail(AfterSalesErrorCodes.StaleRevision, "The request changed meanwhile. Reload and try again.");
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<bool>.Fail(AfterSalesErrorCodes.StaleRevision, "The request changed meanwhile. Reload and try again.");
        }
    }

    private const string Noop = "NOOP";

    private static OperationResult<bool> Bad(string message) => OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, message);
    private static OperationResult<T> Invalid<T>(Dictionary<string, string[]> errors)
        => OperationResult<T>.Fail(AfterSalesErrorCodes.ValidationFailed, "One or more fields are invalid.", errors);
}
