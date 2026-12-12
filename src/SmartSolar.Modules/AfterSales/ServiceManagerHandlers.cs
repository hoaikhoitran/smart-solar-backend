using SmartSolar.Modules.Common.Time;
using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Scheduling.Contracts.Persistence;
using SmartSolar.Modules.Scheduling.Domain;
using SmartSolar.Modules.SystemSettings;
using SmartSolar.Modules.Identity.Constants;

namespace SmartSolar.Modules.AfterSales;

/// <summary>
/// Manager scheduling input. <see cref="CrossZoneAuthorized"/> + <see cref="Reason"/> are required for a technician outside the site's
/// zone; <see cref="Reason"/> is also required to move an existing visit. <see cref="CompanyCaused"/> marks a move that SmartSolar caused
/// (a valid maintenance booking may then be completed during the extension window after the term ends).
/// </summary>
/// <summary>One unapplied-money record (see <see cref="ServiceManagerHandlers.PageUnappliedMoneyAsync"/>).</summary>
public sealed record UnappliedMoneyView(Guid RecordId, decimal Amount, string Reason, Guid CustomerUserId, Guid PaymentAttemptId, Guid? PaymentAttemptItemId,
    Guid? ContractId, Guid? SubscriptionId, Guid? QuotationId, DateTimeOffset RecordedAt);

/// <param name="AfterHoursAuthorized">Manager exception (2026-12-08): the visit may lie outside the technician's configured working hours (night, weekend,
/// across midnight). A reason is required; every other rule (account, scheduling flag, zone, leave, other commitments and buffer) and the existing interval rule
/// (installation.maxAssignmentDays, planning horizon) still apply, the technician still accepts or declines, and nothing is priced differently.</param>
public sealed record ScheduleVisitInput(Guid TechnicianUserId, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, string? Reason, int ExpectedRevision,
    bool CrossZoneAuthorized = false, bool CompanyCaused = false, bool AfterHoursAuthorized = false);

public static class AfterHoursRules
{
    /// <summary>Request history event of a Manager-authorized after-hours visit; detail "{visitId} {reason}".</summary>
    public const string EventType = "VISIT_AFTER_HOURS_AUTHORIZED";
}

/// <param name="RepairMethod">The technical repair method the Manager confirms (ON_SITE, OFF_SITE, REPLACEMENT); omitted = the technician's proposal.</param>
public sealed record CoverageDecision(Guid ItemId, string Coverage, string? Reason, string? RepairMethod = null);

public sealed record AssetCorrection(string? Manufacturer, string? Model, string? SerialNumber, string? PositionCode, string? Specifications, string Reason);

/// <summary>
/// Manager / Admin side of after-sales requests: scheduling technician visits (shared overlap rules and locks), warranty coverage per
/// diagnosed item, disaster-claim decisions (one reconsideration), duplicates, disputed completions, cancellation decisions (unpaid work
/// only: refunds are not handled in this system), and equipment-data corrections with an audit trail.
/// </summary>
public sealed class ServiceManagerHandlers(
    IAfterSalesUnitOfWork data,
    ISchedulingUnitOfWork scheduling,
    InstallationSchedulePlanner planner,
    ISchedulingPolicyProvider policies,
    AfterSalesViews views,
    WorkingCalendar calendar,
    SmartSolar.Modules.Files.FileService files,
    TimeProvider time,
    WarrantyDiagnosisService? diagnosis = null)
{
    // ================================================================== queries

    public async Task<IReadOnlyList<ServiceRequestSummary>> ListAsync(string? status, string? kind, CancellationToken cancellationToken)
        => (await data.ListRequestsAsync(new RequestFilter(Status: status, Kind: kind), cancellationToken)).Select(views.Summary).ToList();

    /// <summary>One page of requests (SQL paging; newest first) with the same filters.</summary>
    public async Task<Common.Paging.PagedResult<ServiceRequestSummary>> PageAsync(string? status, string? kind, Common.Paging.PageRequest page, CancellationToken cancellationToken)
    {
        var (rows, total) = await data.PageRequestsAsync(new RequestFilter(Status: status, Kind: kind), page.Skip, page.PageSize, cancellationToken);
        return page.Result(rows.Select(views.Summary).ToList(), total);
    }

    /// <summary>
    /// Read-only ledger of money received but not applied (duplicate payment of a paid contract, wrong amount, item paid after its deadline), for
    /// reconciliation. Nothing is refunded or resolved here: SmartSolar does not support refunds in the application; how such money is settled is
    /// decided and done outside the system.
    /// </summary>
    public async Task<Common.Paging.PagedResult<UnappliedMoneyView>> PageUnappliedMoneyAsync(Common.Paging.PageRequest page, CancellationToken cancellationToken)
    {
        var (rows, total) = await data.PageUnappliedPaymentsAsync(page.Skip, page.PageSize, cancellationToken);
        return page.Result(rows.Select(r => new UnappliedMoneyView(r.Id, r.Amount, r.Reason, r.CustomerUserId, r.PaymentAttemptId, r.PaymentAttemptItemId, r.ContractId,
            r.SubscriptionId, r.QuotationId, r.RecordedAt)).ToList(), total);
    }

    public async Task<OperationResult<ServiceRequestView>> GetAsync(Guid requestId, CancellationToken cancellationToken)
        => await data.FindRequestAsync(requestId, false, cancellationToken) is { } request
            ? OperationResult<ServiceRequestView>.Ok(await views.RequestAsync(request, forStaff: true, cancellationToken))
            : NotFound();

    // ================================================================== visits

    /// <summary>
    /// Assigns a technician for the next visit the request needs: inspection (new fault), repair (authorized work), maintenance, or
    /// rework (Manager-confirmed complaint). Moving an open visit needs a reason. The technician is checked with the same rules as
    /// installation work (account, role, scheduling flag, working hours, leave, buffer, other commitments); pending survey holds in
    /// the interval make them unavailable. The interval is written to installation_assignment, whose exclusion constraint forbids
    /// overlaps with any other current commitment of that technician.
    /// </summary>
    public async Task<OperationResult<ServiceRequestView>> ScheduleVisitAsync(Guid managerUserId, Guid requestId, ScheduleVisitInput input, CancellationToken cancellationToken)
    {
        // Business V3: enforced in the handler, not only by the route (legacy routes and other callers cannot bypass it).
        if (await RoleProblemAsync(managerUserId, RoleCodes.Admin, cancellationToken) is { } forbidden) return forbidden.As<ServiceRequestView>();
        var request = await data.FindRequestAsync(requestId, false, cancellationToken);
        if (request is null) return NotFound();
        var visits = await data.ListVisitsAsync(requestId, false, cancellationToken);
        var openVisit = visits.FirstOrDefault(v => VisitStatuses.IsOpen(v.Status));
        if (openVisit is not null && VisitStatuses.IsWaitingOnSite(openVisit))
            return Fail(AfterSalesErrorCodes.InvalidState, "The technician is waiting on site to repair during this visit; they continue or finish it first.");
        if (openVisit?.Status == VisitStatuses.InProgress) return Fail(AfterSalesErrorCodes.InvalidState, "The technician already started this visit.");
        var purpose = openVisit?.Purpose ?? PurposeFor(request);
        // Customer-controlled equipment return (2026-12-12): a visit whose only work is returning off-site devices is scheduled only for devices the customer
        // booked (never automatically); a booked return can be scheduled while other items of the request still wait for a decision.
        var returns = await ReturnStateAsync(request, cancellationToken);
        if (purpose is null && returns.Booked && !ServiceRequestStatuses.IsFinal(request.Status)) purpose = VisitPurposes.Repair;
        if (purpose is null) return Fail(AfterSalesErrorCodes.InvalidState, $"A {request.Status} request does not need a visit now.");
        if (openVisit is null && purpose == VisitPurposes.Repair && returns.OnlyReturns && !returns.Booked)
            return Fail(AfterSalesErrorCodes.ReturnNotBooked,
                "The remaining work is returning off-site devices: the customer books the return once the device is ready (it is never scheduled automatically).");
        var reason = Text.Trim(input.Reason, 500);
        if (openVisit is not null && reason is null) return Fail(AfterSalesErrorCodes.ReasonRequired, "A reason is required to move a scheduled visit.");
        if (input.CompanyCaused && reason is null) return Fail(AfterSalesErrorCodes.ReasonRequired, "Record why SmartSolar has to reschedule.");
        if (input.AfterHoursAuthorized && reason is null)
            return Fail(AfterSalesErrorCodes.ReasonRequired, "Record why this visit is authorized outside working hours.");

        var now = time.GetUtcNow();
        var policy = await policies.GetAsync(cancellationToken);
        var startsAt = input.StartsAt.ToUniversalTime();
        var defaultMinutes = purpose == VisitPurposes.Inspection ? policy.Get(AfterSalesSettingKeys.InspectionDurationMinutes) : 120;
        var endsAt = input.EndsAt?.ToUniversalTime() ?? startsAt.AddMinutes(defaultMinutes);
        if (startsAt <= now || endsAt <= startsAt) return Fail(AfterSalesErrorCodes.ValidationFailed, "The visit must start in the future and end after it starts.");
        // Without working hours to bound it, an after-hours visit follows the existing scheduling interval rule (local days spanned ≤ installation.maxAssignmentDays,
        // planning horizon): no separate night-time duration policy.
        if (input.AfterHoursAuthorized && await planner.ValidateIntervalAsync(startsAt, endsAt, now, cancellationToken) is { } invalidInterval)
            return Fail(AfterSalesErrorCodes.ValidationFailed, invalidInterval);

        // A maintenance visit stays inside its term (or the extension window when SmartSolar moved a valid booking).
        DateTimeOffset? extendedUntil = null;
        if (request.Kind == ServiceRequestKinds.Maintenance)
        {
            var entitlement = (await data.FindEntitlementAsync(request.MaintenanceEntitlementId!.Value, false, cancellationToken))!;
            var term = (await data.FindSubscriptionAsync(entitlement.SubscriptionId, false, cancellationToken))!;
            var latest = entitlement.ExtendedUntil ?? term.EndsAt!.Value;
            if (input.CompanyCaused) latest = term.EndsAt!.Value.AddDays(policy.Get(AfterSalesSettingKeys.DelayedMaintenanceExtensionDays));
            if (startsAt < entitlement.PeriodStartsAt || endsAt > latest)
                return Fail(AfterSalesErrorCodes.OutsidePeriod, $"The visit must be between {DisplayTime.Format(entitlement.PeriodStartsAt, calendar.TimeZone)} and {DisplayTime.Format(latest, calendar.TimeZone)}.");
            if (input.CompanyCaused && endsAt > term.EndsAt) extendedUntil = latest;
        }

        // Zone membership: a technician of another zone needs an explicit cross-zone authorization with a reason.
        var site = await scheduling.GetSiteCoverageAsync(request.PropertySiteId, cancellationToken);
        var member = site.Zone is { } zone && (await scheduling.ListTechnicianZonesAsync(input.TechnicianUserId, cancellationToken)).Any(z => z.Id == zone.Id);
        if (!member && (!input.CrossZoneAuthorized || reason is null))
            return Fail(AfterSalesErrorCodes.CrossZoneAuthorizationRequired,
                "The technician is not a member of the site's operational zone: set crossZoneAuthorized = true and give a reason.");
        var current = openVisit is null ? null : await data.FindCurrentAssignmentAsync(openVisit.Id, false, cancellationToken);
        var ignore = current is null ? null : new HashSet<Guid> { current.Id };
        // Inside working hours the normal rules decide; the after-hours authorization only replaces the working-hours rule when the interval needs it.
        var problem = await TechnicianProblemAsync(input.TechnicianUserId, startsAt, endsAt, member ? site.ZoneIds : null, ignore, cancellationToken);
        var afterHours = input.AfterHoursAuthorized && problem?.Code == EligibilityReasons.OutsideWorkingHours;
        if (afterHours) problem = await TechnicianProblemAsync(input.TechnicianUserId, startsAt, endsAt, member ? site.ZoneIds : null, ignore, cancellationToken, afterHours: true);
        if (problem is not null) return Fail(AfterSalesErrorCodes.TechnicianConflict, problem.Message, new { reason = problem.Code });

        try
        {
            var result = await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                var locks = new List<Guid> { input.TechnicianUserId };
                if (current is not null) locks.Add(current.TechnicianUserId);
                await data.LockTechniciansAsync(locks, token);
                // Re-check under the technician lock (survey bookings and installation assignments take the same lock).
                if (await TechnicianProblemAsync(input.TechnicianUserId, startsAt, endsAt, member ? site.ZoneIds : null, ignore, token, afterHours) is { } again)
                    return (OperationResult<bool>.Fail(AfterSalesErrorCodes.TechnicianConflict, again.Message, new { reason = again.Code }), false);
                var tracked = (await data.FindRequestAsync(requestId, true, token))!;
                if (tracked.Revision != input.ExpectedRevision) return (Stale<bool>(tracked.Revision), false);

                if (openVisit is not null)
                {
                    var old = (await data.FindVisitAsync(openVisit.Id, true, token))!;
                    old.Status = VisitStatuses.Cancelled;
                    old.UpdatedAt = now;
                    if (await data.FindCurrentAssignmentAsync(old.Id, true, token) is { } oldAssignment)
                    {
                        oldAssignment.Status = AssignmentStatuses.Replaced;
                        oldAssignment.ClosedAt = now;
                    }
                    await data.SaveChangesAsync(token);   // frees the old interval before the new one is written
                }

                var visit = new ServiceVisit
                {
                    Id = Guid.NewGuid(), RequestId = requestId, Purpose = purpose, Status = VisitStatuses.Scheduled, TechnicianUserId = input.TechnicianUserId,
                    StartsAt = startsAt, EndsAt = endsAt, CompanyRescheduleReason = input.CompanyCaused ? reason : null,
                    // The customer asked for a time; any other time must be confirmed by them before the visit.
                    CustomerConfirmationRequired = tracked.PreferredStartsAt is { } preferred && preferred != startsAt,
                    AssignedByUserId = managerUserId, CreatedAt = now, UpdatedAt = now,
                };
                data.Add(visit);
                await data.SaveChangesAsync(token);
                data.Add(new InstallationAssignment
                {
                    Id = Guid.NewGuid(), ProjectId = tracked.ProjectId, TechnicianUserId = input.TechnicianUserId, StartsAt = startsAt, EndsAt = endsAt,
                    Status = AssignmentStatuses.Pending, AssignedByUserId = managerUserId, AssignedAt = now, AssignmentReason = reason, ServiceVisitId = visit.Id,
                });
                if (extendedUntil is not null)
                {
                    var entitlement = (await data.FindEntitlementAsync(tracked.MaintenanceEntitlementId!.Value, true, token))!;
                    entitlement.ExtendedUntil = extendedUntil;
                    entitlement.UpdatedAt = now;
                    entitlement.Revision++;
                }
                var detail = $"{purpose} visit, technician {input.TechnicianUserId}, {startsAt:O} – {endsAt:O}";
                if (!member) detail += $"; cross-zone: {reason}";
                if (afterHours)
                {
                    detail += $"; after-hours authorized: {reason}";
                    // The exception is kept in the request history (no column on service_visit): "{visitId} {reason}".
                    AfterSalesHistory.Record(data, EventSubjects.Request, requestId, AfterHoursRules.EventType, managerUserId, $"{visit.Id:D} {reason}", now);
                }
                if (input.CompanyCaused) detail += $"; rescheduled by SmartSolar: {reason}";
                else if (openVisit is not null) detail += $"; moved: {reason}";
                AfterSalesHistory.Record(data, EventSubjects.Request, requestId, openVisit is null ? "VISIT_SCHEDULED" : "VISIT_RESCHEDULED", managerUserId, detail, now);
                AfterSalesWorkflow.Move(data, tracked, ServiceRequestStatuses.Scheduled, managerUserId, null, now);
                AfterSalesHistory.Notify(data, input.TechnicianUserId, "VISIT_ASSIGNED", $"New {purpose} visit {tracked.RequestNumber} on {DisplayTime.Format(startsAt, calendar.TimeZone)}.", now, requestId);
                AfterSalesHistory.Notify(data, tracked.CustomerUserId, "VISIT_SCHEDULED",
                    visit.CustomerConfirmationRequired
                        ? $"We propose {DisplayTime.Format(startsAt, calendar.TimeZone)} for {tracked.RequestNumber}; please confirm the appointment."
                        : $"Your {purpose.ToLowerInvariant()} visit for {tracked.RequestNumber} is planned for {DisplayTime.Format(startsAt, calendar.TimeZone)}.", now, requestId);
                await data.SaveChangesAsync(token);
                return (OperationResult<bool>.Ok(true), true);
            }, cancellationToken);
            return result.Succeeded ? await ViewAsync(requestId, cancellationToken) : result.As<ServiceRequestView>();
        }
        catch (PersistenceConflictException ex) when (ex.Kind == PersistenceConflictException.ExclusionViolation)
        {
            return Fail(AfterSalesErrorCodes.TechnicianConflict, "The technician already has another commitment in this interval.");
        }
        catch (PersistenceConflictException)
        {
            return Fail(AfterSalesErrorCodes.StaleRevision, "The request changed meanwhile. Reload and try again.");
        }
    }

    /// <summary>
    /// Off-site return state of a request: <c>Booked</c> = a device ready to return was booked by the customer; <c>OnlyReturns</c> = every open authorized item
    /// is the work of a device still off site (its own item or its purchased replacement item), i.e. a repair visit would only return devices.
    /// </summary>
    private async Task<(bool Booked, bool OnlyReturns)> ReturnStateAsync(ServiceRequest request, CancellationToken token)
    {
        var receipts = (await data.ListPickupReceiptsAsync(request.Id, false, token)).Where(r => r.Status == PickupReceiptStatuses.Confirmed).ToList();
        if (receipts.Count == 0) return (false, false);
        var offSite = (await data.ListPickupItemsAsync(receipts.Select(r => r.Id).ToList(), false, token)).Where(i => i.Status == PickupItemStatuses.UnderRepair).ToList();
        if (offSite.Count == 0) return (false, false);
        var linked = offSite.Select(i => i.ServiceItemId).Concat(offSite.Where(i => i.ReplacementServiceItemId is not null).Select(i => i.ReplacementServiceItemId!.Value)).ToHashSet();
        var open = (await data.ListItemsAsync(request.Id, false, token)).Where(i => i.Status == ItemStatuses.Authorized).ToList();
        return (offSite.Any(i => i.ReturnReadyAt is not null && i.ReturnBookedAt is not null), open.All(i => linked.Contains(i.Id)));
    }

    /// <summary>The visit purpose a request needs in its current status (null: no visit needed now).</summary>
    private static string? PurposeFor(ServiceRequest request) => (request.Kind, request.Status) switch
    {
        (ServiceRequestKinds.Fault, ServiceRequestStatuses.Submitted) => VisitPurposes.Inspection,
        (ServiceRequestKinds.Fault, ServiceRequestStatuses.ReadyForWork) => VisitPurposes.Repair,
        (ServiceRequestKinds.Maintenance, ServiceRequestStatuses.Submitted) => VisitPurposes.Maintenance,
        // Technician-priced one-time maintenance (2026-11-18): inspected first, maintained after payment.
        (ServiceRequestKinds.OneTimeMaintenance, ServiceRequestStatuses.Submitted) => VisitPurposes.Inspection,
        (ServiceRequestKinds.OneTimeMaintenance, ServiceRequestStatuses.ReadyForWork) => VisitPurposes.Maintenance,
        (_, ServiceRequestStatuses.ReworkRequired) => VisitPurposes.Rework,
        _ => null,
    };

    private sealed record TechnicianProblem(string Code, string Message);

    private async Task<TechnicianProblem?> TechnicianProblemAsync(Guid technicianUserId, DateTimeOffset startsAt, DateTimeOffset endsAt,
        IReadOnlyCollection<Guid>? zoneIds, IReadOnlySet<Guid>? ignore, CancellationToken token, bool afterHours = false)
    {
        if (afterHours) return await AfterHoursProblemAsync(technicianUserId, startsAt, endsAt, zoneIds, ignore, token);
        var (_, reason, plan) = await planner.CheckAsync(technicianUserId, startsAt, endsAt, zoneIds, ignore, token);
        if (reason is not null) return new TechnicianProblem(reason, $"The technician cannot take this interval ({reason}).");
        // Survey capacity holds are not moved automatically for after-sales visits: pick another time or technician.
        if (plan is { } p && p.HoldIds.Count > 0)
            return new TechnicianProblem("SURVEY_HOLD_CONFLICT", "The technician has a pending survey appointment in this interval.");
        return null;
    }

    /// <summary>
    /// The shared rules without the working-hours rule (Manager-authorized after-hours visit): active TECHNICIAN account, scheduling enabled, zone
    /// membership, no leave overlapping the interval, and every other commitment — survey holds included — kept at the configured buffer. Each local
    /// date the interval touches is loaded, so an interval across midnight is checked on both days.
    /// </summary>
    private async Task<TechnicianProblem?> AfterHoursProblemAsync(Guid technicianUserId, DateTimeOffset startsAt, DateTimeOffset endsAt,
        IReadOnlyCollection<Guid>? zoneIds, IReadOnlySet<Guid>? ignore, CancellationToken token)
    {
        var eligibility = planner.Eligibility;
        var days = new List<TechnicianDayState>();
        var last = calendar.LocalDateOf(endsAt.AddTicks(-1));
        for (var date = calendar.LocalDateOf(startsAt); date <= last; date = date.AddDays(1))
            days.AddRange(await eligibility.LoadDaysAsync(date, new TechnicianScope([technicianUserId], SchedulableOnly: false), token));
        if (days.Count == 0) return new TechnicianProblem(EligibilityReasons.TechnicianInactive, $"The technician cannot take this interval ({EligibilityReasons.TechnicianInactive}).");
        if (days.Any(d => d.Blocked.Any(b => b.StartsAtUtc < endsAt && startsAt < b.EndsAtUtc)))
            return new TechnicianProblem(EligibilityReasons.OnLeave, $"The technician cannot take this interval ({EligibilityReasons.OnLeave}).");
        var unrestricted = days.Select(d => d with { WorkingIntervals = null }).ToList();
        var reason = EligibilityRules.CheckSpan(unrestricted, new EligibilityRequest(startsAt, endsAt, zoneIds, ignore, CountsTowardDailyLimit: false), eligibility.Buffer);
        return reason is null ? null : new TechnicianProblem(reason, $"The technician cannot take this interval ({reason}).");
    }

    // ================================================================== coverage and claims

    /// <summary>
    /// Sets the coverage of the diagnosed items. Warranty priority: installation warranty or a previous paid repair's warranty first
    /// (free), then disaster protection (only after the claim was approved), otherwise chargeable. Free items are authorized at once;
    /// the others wait for a Sales quotation.
    /// </summary>
    public async Task<OperationResult<ServiceRequestView>> DecideCoverageAsync(Guid managerUserId, Guid requestId, IReadOnlyList<CoverageDecision> decisions,
        CancellationToken cancellationToken, int? expectedRevision = null)
    {
        if (decisions.Count == 0) return Fail(AfterSalesErrorCodes.ValidationFailed, "Give a decision for at least one item.");
        return await MutateAsync(requestId, expectedRevision, async (request, now, token) =>
        {
            if (ServiceRequestStatuses.IsFinal(request.Status)) return Bad("The request is closed.");
            if (await RoleProblemAsync(managerUserId, RoleCodes.Manager, token) is { } forbidden) return forbidden;
            var items = await data.ListItemsAsync(requestId, true, token);
            // Business V3: a structured diagnosis is decided on the exact request revision the Manager reviewed (a correction or re-evaluation bumps it).
            if (expectedRevision is null && items.Any(i => i.DiagnosisState is not null && decisions.Any(d => d.ItemId == i.Id)))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, "expectedRevision is required to decide items with a structured diagnosis.");
            request.Revision++;
            request.UpdatedAt = now;
            var claim = await data.FindClaimForRequestAsync(requestId, false, token);
            foreach (var decision in decisions)
            {
                var item = items.FirstOrDefault(i => i.Id == decision.ItemId);
                if (item is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.ItemNotFound, "Item was not found.");
                if (item.Status != ItemStatuses.Open) return Bad("Only items still open can be decided.");
                var problem = decision.Coverage switch
                {
                    ItemCoverages.InstallationWarranty when request.InstallationWarrantyEndsAt is null
                        => "No installation warranty duration is recorded for this contract (signed before warranty options existed); decide the item as chargeable or follow the legacy-contract policy.",
                    ItemCoverages.InstallationWarranty when !request.WithinInstallationWarranty => "The installation warranty had ended when the fault was reported.",
                    ItemCoverages.RepairWarranty when !request.WithinRepairWarranty => "No paid-repair warranty covered this installation when the fault was reported.",
                    ItemCoverages.DisasterProtection when claim?.Status != ClaimStatuses.Approved => "Approve the disaster-protection claim first.",
                    ItemCoverages.ManufacturerWarranty => null,
                    ItemCoverages.WarrantyExtension => null,
                    ItemCoverages.Chargeable or ItemCoverages.InstallationWarranty or ItemCoverages.RepairWarranty or ItemCoverages.DisasterProtection => null,
                    _ => "Unknown coverage.",
                };
                if (problem is not null) return Bad(problem);
                // Business V3: a structured diagnosis is re-evaluated on the server and the coverage must be supported by its contractual evaluation.
                if (diagnosis is not null && await diagnosis.CoverageProblemAsync(request, item, decision.Coverage, decision.Reason, token,
                        decision.RepairMethod?.Trim().ToUpperInvariant()) is { } unsupported)
                    return unsupported;
                if (item.DiagnosisState is not null)
                {
                    var method = decision.RepairMethod?.Trim().ToUpperInvariant() ?? item.RepairMethod;
                    if (method is null || !RepairMethods.All.Contains(method))
                        return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed,
                            $"Item {item.Id}: confirm the repair method ({string.Join(", ", RepairMethods.All)}).");
                    item.RepairMethod = method;
                    item.RepairMethodApprovedByUserId = managerUserId;
                    item.RepairMethodApprovedAt = now;
                }
                item.CoverageDecidedByUserId = managerUserId;
                item.CoverageDecidedAt = now;
                // A covered (free) V3 repair commits its repair warranty now from the active repair policy; without one, none is committed (recorded).
                if (diagnosis is not null && item.DiagnosisState is not null && !ItemCoverages.NeedsQuotation(decision.Coverage) && decision.Coverage != ItemCoverages.Pending
                    && await diagnosis.SnapshotRepairPolicyAsync(request, item, now, token) is { } noRepairPolicy)
                    AfterSalesHistory.Record(data, EventSubjects.Request, requestId, "REPAIR_POLICY_MISSING", managerUserId,
                        $"item {item.Id}: {noRepairPolicy.Message} No repair warranty is committed for this covered repair.", now);
                var asset = item.AssetId is { } linked ? await data.FindAssetAsync(linked, false, token) : null;
                // Manufacturer warranty (owner policy 2026-12-08): free for the customer when the item's device has a dated catalog warranty (it starts at the
                // customer's acceptance of the installation) that covered the fault's report time. Unknown or unverified warranties are never assumed.
                if (decision.Coverage == ItemCoverages.ManufacturerWarranty)
                {
                    if (asset is not { WarrantySource: EquipmentWarrantySources.CatalogProduct, WarrantyEndsAt: { } warrantyEnd })
                        return OperationResult<bool>.Fail(AfterSalesErrorCodes.WarrantySourceUnverified,
                            "The item's device has no dated, verified manufacturer warranty (it starts at the customer's acceptance of the installation, for the catalog duration).");
                    if (request.CreatedAt >= warrantyEnd) return Bad("The manufacturer warranty had ended when the fault was reported.");
                }

if (decision.Coverage == ItemCoverages.WarrantyExtension)
{
    if (asset is null ||
        asset.AssetType != AssetTypes.Panel ||
        asset.ProjectId != request.ProjectId)
    {
        return Bad(
            "The item must reference a panel of this installation.");
    }

    var allocations =
        await data.ListCoverageAllocationsForAssetAsync(
            asset.Id, false, token);

    var covered = false;

    foreach (var allocation in allocations)
    {
        if (allocation.Kind != ServicePackageKinds.WarrantyExtension ||
            allocation.UnitCount != 1)
        {
            continue;
        }

        var subscription = await data.FindSubscriptionAsync(
            allocation.SubscriptionId, false, token);

        if (subscription is null)
            continue;

        if (subscription.Kind == ServicePackageKinds.WarrantyExtension &&
            subscription.CustomerUserId == request.CustomerUserId &&
            subscription.ProjectId == request.ProjectId &&
            subscription.CoverageScope == CoverageScopes.Panel &&
            subscription.PaidAt is { } paidAt &&
            paidAt <= request.CreatedAt &&
            subscription.Status is
                (SubscriptionStatuses.Active or
                 SubscriptionStatuses.Expired or
                 SubscriptionStatuses.Paid) &&
            subscription.StartsAt is { } startsAt &&
            subscription.EndsAt is { } endsAt &&
            startsAt <= request.CreatedAt &&
            endsAt > request.CreatedAt)
        {
            covered = true;
            break;
        }
    }

    if (!covered)
    {
        return Bad(
            "No warranty extension covered this fault.");
    }
}

                // Disaster protection (2026-12-10): an approved claim covers only equipment its own term protects (never unrelated or uncovered items).
                if (decision.Coverage == ItemCoverages.DisasterProtection && await DisasterCoverageProblemAsync(request, claim!, asset, token) is { } disasterProblem)
                    return Bad(disasterProblem);
                // Snapshot of the equipment-warranty facts the decision was made with (later catalog or asset changes do not rewrite it).
                item.EquipmentWarrantyMonths = asset?.WarrantyMonths;
                item.EquipmentWarrantySource = asset?.WarrantySource;
                item.EquipmentWarrantyEndsAt = asset?.WarrantyEndsAt;
                item.Coverage = decision.Coverage;
                item.CoverageReason = Text.Trim(decision.Reason, 1000);
                if (!ItemCoverages.NeedsQuotation(item)) item.Status = ItemStatuses.Authorized;
                item.UpdatedAt = now;
                // The decision names the category it used; the item's equipment (manufacturer) warranty is recorded as a separate fact, so an
                // ended installation warranty is never mistaken for an ended equipment warranty. Who handles a manufacturer claim is not defined yet.
                var equipment = asset is null ? "no installed asset linked"
                    : asset.WarrantyMonths is { } months
                        ? asset.WarrantyEndsAt is { } ends
                            ? $"equipment warranty {months} months ({asset.WarrantySource ?? "unknown source"}), {asset.WarrantyStartsAt:yyyy-MM-dd} → {ends:yyyy-MM-dd} UTC"
                            : $"equipment warranty {months} months ({asset.WarrantySource ?? "unknown source"}), start not determined, asset registered {asset.RegisteredAt:yyyy-MM-dd} UTC"
                        : "equipment warranty unknown (no catalog warranty)";
                AfterSalesHistory.Record(data, EventSubjects.Request, requestId, "COVERAGE_DECIDED", managerUserId,
                    $"item {item.Id}: {item.Coverage}{(item.ChargeableRemedies is { } payable ? $" (partial: payable {payable})" : "")}; {item.CoverageReason}; considered: {equipment}", now);
            }
            // Work already on site (a supplementary item found during repair) does not change the request status until the report.
            if (request.Status is not (ServiceRequestStatuses.InProgress or ServiceRequestStatuses.Scheduled))
                AfterSalesWorkflow.Move(data, request, AfterSalesWorkflow.NextStatus(items), managerUserId, "coverage decided", now);
            if (items.Any(i => ItemCoverages.NeedsQuotation(i) && i.Status == ItemStatuses.Open))
                await AfterSalesWorkflow.OpenTaskAsync(data, SalesTaskTypes.RepairQuotation, request.CustomerUserId, requestId, null, "Prepare the repair quotation.", now, token);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "COVERAGE_DECIDED", $"The diagnosis of {request.RequestNumber} was reviewed.", now, requestId);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>
    /// Why an item cannot be covered by the request's approved disaster claim: the term must be this customer's paid term of this installation, in force at
    /// the incident for the claimed disaster type (waiting period included), and the item's equipment must be of this installation; a PANEL-scope term
    /// (full-contract or legacy partial) covers only the panel rows allocated to it. Null = coverable.
    /// </summary>
    private async Task<string?> DisasterCoverageProblemAsync(ServiceRequest request, DisasterClaim claim, Installations.InstalledAsset? asset, CancellationToken token)
    {
        var term = claim.SubscriptionId is { } termId ? await data.FindSubscriptionAsync(termId, false, token) : null;
        var installation = await data.GetInstallationAsync(request.ProjectId, token);
        if (term is null || term.Kind != ServicePackageKinds.DisasterProtection || term.CustomerUserId != request.CustomerUserId
            || installation is null || term.ContractId != installation.ContractId)
            return "The approved claim has no disaster-protection term of this customer's installation.";
        if (term.StartsAt is null || term.Status is not (SubscriptionStatuses.Active or SubscriptionStatuses.Expired))
            return "The disaster-protection term of the claim is not a paid term that has started.";
        if (AfterSalesRules.DisasterIneligibility(term, claim.DisasterType, claim.IncidentOccurredAt, request.CreatedAt) is { } ineligible) return ineligible;
        if (asset is not null && asset.ProjectId != request.ProjectId) return "The item's equipment does not belong to this installation.";
        if (term.CoverageScope != CoverageScopes.Panel) return null;
        if (asset is null) return "Per-panel disaster protection covers only its allocated panels: link the item to the damaged panel.";
        return (await data.ListCoverageAllocationsAsync([term.Id], token)).Any(a => a.InstalledAssetId == asset.Id)
            ? null
            : $"{PanelCoverageRules.Describe(asset)} is not covered by the disaster-protection term of this claim.";
    }

    /// <summary>
    /// Approves or rejects a disaster-protection claim on the technician's evidence. A rejection needs a reason; the customer may then ask
    /// once for reconsideration, which is decided here again (both decisions stay in the history).
    /// </summary>
    public async Task<OperationResult<ServiceRequestView>> DecideClaimAsync(Guid managerUserId, Guid requestId, bool approve, string? reason, CancellationToken cancellationToken)
    {
        // Business V3: enforced in the handler, not only by the route (legacy routes and other callers cannot bypass it).
        if (await RoleProblemAsync(managerUserId, RoleCodes.Manager, cancellationToken) is { } forbidden) return forbidden.As<ServiceRequestView>();
        var why = Text.Trim(reason, 1000);
        if (!approve && why is null) return Fail(AfterSalesErrorCodes.ReasonRequired, "A rejection reason is required.");
        return await MutateAsync(requestId, null, async (request, now, token) =>
        {
            var claim = await data.FindClaimForRequestAsync(requestId, true, token);
            if (claim is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.RequestNotFound, "This request has no disaster-protection claim.");
            if (claim.Status is not (ClaimStatuses.Submitted or ClaimStatuses.ReconsiderationRequested))
                return Bad($"A {claim.Status} claim cannot be decided.");
            if (claim.Status == ClaimStatuses.ReconsiderationRequested) claim.FirstDecisionReason ??= claim.DecisionReason;
            claim.Status = approve ? ClaimStatuses.Approved : ClaimStatuses.Rejected;
            claim.DecisionReason = why;
            claim.DecidedByUserId = managerUserId;
            claim.DecidedAt = now;
            claim.UpdatedAt = now;
            claim.Revision++;
            AfterSalesHistory.Record(data, EventSubjects.Claim, claim.Id, approve ? "CLAIM_APPROVED" : "CLAIM_REJECTED", managerUserId, why, now);
            AfterSalesHistory.Record(data, EventSubjects.Request, requestId, approve ? "CLAIM_APPROVED" : "CLAIM_REJECTED", managerUserId, why, now);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "CLAIM_DECIDED",
                approve ? $"Your disaster-protection claim for {request.RequestNumber} was approved." : $"Your disaster-protection claim for {request.RequestNumber} was rejected: {why}",
                now, requestId);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    // ================================================================== duplicates, disputes, cancellations

    /// <summary>Closes a duplicate request without sending another technician; the history and the link to the original are kept.</summary>
    public async Task<OperationResult<ServiceRequestView>> MarkDuplicateAsync(Guid managerUserId, Guid requestId, Guid originalRequestId, string? reason,
        CancellationToken cancellationToken)
    {
        // Business V3: enforced in the handler, not only by the route (legacy routes and other callers cannot bypass it).
        if (await RoleProblemAsync(managerUserId, RoleCodes.Admin, cancellationToken) is { } forbidden) return forbidden.As<ServiceRequestView>();
        var original = await data.FindRequestAsync(originalRequestId, false, cancellationToken);
        if (original is null || originalRequestId == requestId) return Fail(AfterSalesErrorCodes.RequestNotFound, "The original request was not found.");
        return await MutateAsync(requestId, null, async (request, now, token) =>
        {
            if (ServiceRequestStatuses.IsFinal(request.Status)) return Bad("The request is already closed.");
            if (request.ProjectId != original.ProjectId) return Bad("A duplicate must belong to the same installation.");
            if (await data.HasEquipmentOffSiteAsync(request.Id, token)) return EquipmentOffSite();
            if ((await data.ListQuotationsAsync(requestId, false, token)).Any(q => q.Status == QuotationStatuses.Paid))
                return Bad("A request with a paid quotation cannot be closed as a duplicate.");
            if (await data.HasCashReceiptUnderReviewAsync(request.Id, token)) return CashUnderReview();
            await CloseEverythingAsync(request, managerUserId, "duplicate", now, token);
            request.DuplicateOfRequestId = originalRequestId;
            AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.ClosedDuplicate, managerUserId, $"duplicate of {original.RequestNumber}: {Text.Trim(reason, 500)}", now);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "REQUEST_DUPLICATE",
                $"{request.RequestNumber} was merged into {original.RequestNumber} (same problem).", now, requestId);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>
    /// The customer rejected the completed work. A valid complaint → REWORK_REQUIRED (schedule a rework visit; no extra maintenance visit is
    /// consumed). Otherwise the request goes back to the customer for acceptance — silence is never acceptance.
    /// </summary>
    public async Task<OperationResult<ServiceRequestView>> ReviewDisputeAsync(Guid managerUserId, Guid requestId, bool requireRework, string? note,
        CancellationToken cancellationToken)
    {
        // Business V3: enforced in the handler, not only by the route (legacy routes and other callers cannot bypass it).
        if (await RoleProblemAsync(managerUserId, RoleCodes.Manager, cancellationToken) is { } forbidden) return forbidden.As<ServiceRequestView>();
        var why = Text.Trim(note, 1000);
        if (why is null) return Fail(AfterSalesErrorCodes.ReasonRequired, "Explain the decision to the customer.");
        return await MutateAsync(requestId, null, (request, now, _) =>
        {
            if (request.Status != ServiceRequestStatuses.Disputed) return Task.FromResult(Bad("Only a disputed completion can be reviewed."));
            AfterSalesWorkflow.Move(data, request, requireRework ? ServiceRequestStatuses.ReworkRequired : ServiceRequestStatuses.PendingCustomerAcceptance,
                managerUserId, why, now);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "DISPUTE_REVIEWED",
                requireRework ? $"We will redo the work of {request.RequestNumber}." : $"Please review {request.RequestNumber} again: {why}", now, requestId);
            return Task.FromResult(OperationResult<bool>.Ok(true));
        }, cancellationToken);
    }

    /// <summary>
    /// Decides a customer's cancellation request for work that has not started. Rejecting keeps the request going. Approving cancels the
    /// request when nothing was paid; when a quotation was paid the approval is refused (409 AFTER_SALES_PAID_CANCELLATION_UNSUPPORTED):
    /// cancelling paid work owes the customer money, and refunds are not handled in this system.
    /// </summary>
    public async Task<OperationResult<ServiceRequestView>> DecideCancellationAsync(Guid managerUserId, Guid requestId, bool approve, string? note,
        CancellationToken cancellationToken)
        => await MutateAsync(requestId, null, async (request, now, token) =>
        {
            if (request.CancellationRequestedAt is null) return Bad("The customer did not request a cancellation.");
            if (!approve)
            {
                AfterSalesHistory.Record(data, EventSubjects.Request, requestId, "CANCELLATION_REJECTED", managerUserId, Text.Trim(note, 1000), now);
                request.CancellationRequestedAt = null;
                request.UpdatedAt = now;
                request.Revision++;
                AfterSalesHistory.Notify(data, request.CustomerUserId, "CANCELLATION_REJECTED", $"The cancellation of {request.RequestNumber} was not approved.", now, requestId);
                return OperationResult<bool>.Ok(true);
            }
            if ((await data.ListVisitsAsync(requestId, false, token)).Any(v => v.Status is VisitStatuses.InProgress))
                return Bad("Work has started: use the exceptional stop instead.");
            if (await data.HasEquipmentOffSiteAsync(request.Id, token)) return EquipmentOffSite();
            var paid = await PaidAmountAsync(requestId, token);
            if (paid > 0)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.PaidCancellationUnsupported,
                    $"The customer paid {paid:0} VND for this work: paid work cannot be cancelled in the application (SmartSolar does not support refunds). Reject the request, or handle the case outside the system first.");
            if (await data.HasCashReceiptUnderReviewAsync(request.Id, token)) return CashUnderReview();
            await CloseEverythingAsync(request, managerUserId, "cancelled", now, token);
            request.CancelledAt = now;
            AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.Cancelled, managerUserId, Text.Trim(note, 500), now);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "CANCELLATION_APPROVED", $"{request.RequestNumber} was cancelled.", now, requestId);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);

    /// <summary>
    /// Exceptional stop of a request after work started (the customer cannot cancel it online). Nothing is refunded or recorded as owed:
    /// refunds are not handled in this system; free warranty work never costs a cancellation fee.
    /// </summary>
    public async Task<OperationResult<ServiceRequestView>> StopWorkAsync(Guid managerUserId, Guid requestId, string? reason, CancellationToken cancellationToken)
    {
        // Business V3: enforced in the handler, not only by the route (legacy routes and other callers cannot bypass it).
        if (await RoleProblemAsync(managerUserId, RoleCodes.Manager, cancellationToken) is { } forbidden) return forbidden.As<ServiceRequestView>();
        var why = Text.Trim(reason, 1000);
        if (why is null) return Fail(AfterSalesErrorCodes.ReasonRequired, "A reason is required.");
        return await MutateAsync(requestId, null, async (request, now, token) =>
        {
            if (ServiceRequestStatuses.IsFinal(request.Status)) return Bad("The request is already closed.");
            if (await data.HasCashReceiptUnderReviewAsync(request.Id, token)) return CashUnderReview();
            if (await data.HasEquipmentOffSiteAsync(request.Id, token)) return EquipmentOffSite();
            await CloseEverythingAsync(request, managerUserId, "work stopped", now, token);
            request.CancelledAt = now;
            request.CancellationReason ??= why;
            AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.Cancelled, managerUserId, "work stopped: " + why, now);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "WORK_STOPPED", $"{request.RequestNumber} was stopped: {why}", now, requestId);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>
    /// One-time maintenance that SmartSolar cannot provide (no suitable technician; the customer rejected the alternatives): the request is
    /// cancelled when nothing was paid. A paid maintenance cannot be closed this way (409 AFTER_SALES_PAID_CANCELLATION_UNSUPPORTED): the
    /// customer would be owed money and refunds are not handled in this system.
    /// </summary>
    public async Task<OperationResult<ServiceRequestView>> ConfirmCannotFulfillAsync(Guid managerUserId, Guid requestId, string? reason, CancellationToken cancellationToken)
    {
        // Business V3: enforced in the handler, not only by the route (legacy routes and other callers cannot bypass it).
        if (await RoleProblemAsync(managerUserId, RoleCodes.Manager, cancellationToken) is { } forbidden) return forbidden.As<ServiceRequestView>();
        var why = Text.Trim(reason, 1000);
        if (why is null) return Fail(AfterSalesErrorCodes.ReasonRequired, "A reason is required.");
        return await MutateAsync(requestId, null, async (request, now, token) =>
        {
            if (request.Kind != ServiceRequestKinds.OneTimeMaintenance || ServiceRequestStatuses.IsFinal(request.Status))
                return Bad("Only an open one-time maintenance request can be closed this way.");
            if ((await data.ListVisitsAsync(requestId, false, token)).Any(v => v.Status is VisitStatuses.InProgress or VisitStatuses.Reported))
                return Bad("The maintenance was already performed.");
            var paid = await PaidAmountAsync(requestId, token);
            if (paid > 0)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.PaidCancellationUnsupported,
                    $"The customer paid {paid:0} VND for this maintenance: paid work cannot be closed as not fulfilled in the application (SmartSolar does not support refunds). Handle the case outside the system first.");
            if (await data.HasCashReceiptUnderReviewAsync(request.Id, token)) return CashUnderReview();
            await CloseEverythingAsync(request, managerUserId, "not fulfilled", now, token);
            request.CancelledAt = now;
            request.CancellationReason ??= why;
            AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.Cancelled, managerUserId, "SmartSolar could not fulfil: " + why, now);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "SERVICE_NOT_FULFILLED", $"We are sorry: {request.RequestNumber} could not be scheduled.", now, requestId);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>What the customer paid for the request (PAID quotations), in VND.</summary>
    private async Task<decimal> PaidAmountAsync(Guid requestId, CancellationToken token)
        => (await data.ListQuotationsAsync(requestId, false, token)).Where(q => q.Status == QuotationStatuses.Paid).Sum(q => q.CustomerAmount);

    // ================================================================== equipment corrections

    /// <summary>Corrects factual equipment data after acceptance (reason, old and new values in the audit trail). The customer does not accept again.</summary>
    public async Task<OperationResult<AssetView>> CorrectAssetAsync(Guid managerUserId, Guid assetId, AssetCorrection input, CancellationToken cancellationToken)
    {
        var reason = Text.Trim(input.Reason, 500);
        if (reason is null) return OperationResult<AssetView>.Fail(AfterSalesErrorCodes.ReasonRequired, "A reason for the correction is required.");
        var asset = await data.FindAssetAsync(assetId, false, cancellationToken);
        if (asset is null) return OperationResult<AssetView>.Fail(AfterSalesErrorCodes.AssetNotFound, "Asset was not found.");
        // A device away for off-site repair keeps the identity it was picked up with: its return is verified against that serial (2026-12-08).
        if ((await data.ListActivePickupItemsForAssetsAsync([assetId], cancellationToken)).Count > 0)
            return OperationResult<AssetView>.Fail(AfterSalesErrorCodes.EquipmentOffSite, "The device is in an off-site repair; its data cannot be corrected until it is returned.");
        var manufacturer = Text.Trim(input.Manufacturer, 100) ?? asset.Manufacturer;
        var serial = Text.Trim(input.SerialNumber, 100) ?? asset.SerialNumber;
        // A lot confirmed by count has no single serial number: devices of a lot are identified when they are replaced, never retyped here.
        if (serial is not null && asset.SerialNumber is null && asset.Quantity > 1)
            return OperationResult<AssetView>.Fail(AfterSalesErrorCodes.ValidationFailed, $"This row confirms {asset.Quantity} units without serial numbers; it cannot carry one serial number.");
        if (serial is not null && (manufacturer != asset.Manufacturer || serial != asset.SerialNumber) && await data.SerialExistsAsync(manufacturer, serial, assetId, cancellationToken))
            return OperationResult<AssetView>.Fail(AfterSalesErrorCodes.DuplicateSerial, "Another asset already has this manufacturer and serial number.");
        try
        {
            var updated = await data.ExecuteInTransactionAsync<InstalledAsset>(async token =>
            {
                var tracked = (await data.FindAssetAsync(assetId, true, token))!;
                var before = $"{tracked.Manufacturer} | {tracked.Model} | {tracked.SerialNumber} | {tracked.PositionCode} | {tracked.Specifications}";
                tracked.Manufacturer = manufacturer;
                tracked.Model = Text.Trim(input.Model, 100) ?? tracked.Model;
                tracked.SerialNumber = serial;
                tracked.PositionCode = input.PositionCode is null ? tracked.PositionCode : Text.Trim(input.PositionCode, 50);
                tracked.Specifications = input.Specifications is null ? tracked.Specifications : Text.Trim(input.Specifications, 500);
                var after = $"{tracked.Manufacturer} | {tracked.Model} | {tracked.SerialNumber} | {tracked.PositionCode} | {tracked.Specifications}";
                AfterSalesHistory.Record(data, EventSubjects.Asset, assetId, "ASSET_CORRECTED", managerUserId, $"{reason}. before: {before}; after: {after}", time.GetUtcNow());
                await data.SaveChangesAsync(token);
                return (tracked, true);
            }, cancellationToken);
            return OperationResult<AssetView>.Ok(AfterSalesViews.Asset(updated));
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<AssetView>.Fail(AfterSalesErrorCodes.DuplicateSerial, "Another asset already has this manufacturer and serial number.");
        }
    }

    /// <summary>
    /// Records the verified, product-specific activation (start) date of an asset's manufacturer warranty, with the verified document that
    /// proves it and a reason. Only for a duration that comes from the catalog product (never from an unverified legacy value). The end is
    /// start + catalog months in the business calendar. Recorded once: a correction process is not defined. This makes eligibility a fact;
    /// it does not decide coverage, which stays refused until the claim handling and payer are approved.
    /// </summary>
    public async Task<OperationResult<AssetView>> RecordWarrantyActivationAsync(Guid managerUserId, Guid assetId, DateTimeOffset? activatedAt, Guid? evidenceFileId,
        string? reason, CancellationToken cancellationToken)
    {
        var why = Text.Trim(reason, 500);
        if (why is null) return OperationResult<AssetView>.Fail(AfterSalesErrorCodes.ReasonRequired, "A reason is required.");
        if (activatedAt is not { } start || start > time.GetUtcNow())
            return OperationResult<AssetView>.Fail(AfterSalesErrorCodes.ValidationFailed, "activatedAt is required and cannot be in the future.");
        if (evidenceFileId is not { } fileId)
            return OperationResult<AssetView>.Fail(AfterSalesErrorCodes.ValidationFailed, "A verified document proving the activation date is required.");
        var verified = await files.RequireVerifiedAsync([fileId], SmartSolar.Modules.Files.FilePurposes.ProjectDocument, null, cancellationToken);
        if (!verified.Succeeded) return verified.As<AssetView>();
        var asset = await data.FindAssetAsync(assetId, false, cancellationToken);
        if (asset is null) return OperationResult<AssetView>.Fail(AfterSalesErrorCodes.AssetNotFound, "Asset was not found.");
        try
        {
            var outcome = await data.ExecuteInTransactionAsync<OperationResult<InstalledAsset>>(async token =>
            {
                var tracked = (await data.FindAssetAsync(assetId, true, token))!;
                if (tracked.WarrantySource != EquipmentWarrantySources.CatalogProduct || tracked.WarrantyMonths is not { } months)
                    return (OperationResult<InstalledAsset>.Fail(AfterSalesErrorCodes.WarrantySourceUnverified,
                        "The asset has no verified catalog warranty duration; no end date is derived from an unverified value."), false);
                if (tracked.WarrantyStartsAt is not null)
                    return (OperationResult<InstalledAsset>.Fail(AfterSalesErrorCodes.WarrantyActivationRecorded, "The warranty activation date is already recorded."), false);
                tracked.WarrantyStartsAt = start.ToUniversalTime();
                tracked.WarrantyEndsAt = AfterSalesRules.AddMonths(start, months, calendar.TimeZone);
                AfterSalesHistory.Record(data, EventSubjects.Asset, assetId, "WARRANTY_ACTIVATION_RECORDED", managerUserId,
                    $"start {tracked.WarrantyStartsAt:O}, end {tracked.WarrantyEndsAt:O} ({months} months, catalog); evidence {fileId}; {why}", time.GetUtcNow());
                await data.SaveChangesAsync(token);
                return (OperationResult<InstalledAsset>.Ok(tracked), true);
            }, cancellationToken);
            return outcome.Succeeded ? OperationResult<AssetView>.Ok(AfterSalesViews.Asset(outcome.Value!)) : outcome.As<AssetView>();
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<AssetView>.Fail(AfterSalesErrorCodes.WarrantyActivationRecorded, "The asset changed meanwhile. Reload and try again.");
        }
    }

    // ================================================================== helpers

    /// <summary>Cancels open visits, open quotations (support released) and open Sales tasks; frees a maintenance visit for re-booking.</summary>
    private async Task CloseEverythingAsync(ServiceRequest request, Guid actorUserId, string reason, DateTimeOffset now, CancellationToken token)
    {
        await AfterSalesWorkflow.CancelOpenVisitsAsync(data, request.Id, reason, now, token);
        foreach (var quotation in (await data.ListQuotationsAsync(request.Id, true, token)).Where(q => QuotationStatuses.IsOpen(q.Status)))
            await AfterSalesWorkflow.CloseQuotationAsync(data, quotation, QuotationStatuses.Cancelled, ItemStatuses.Declined, actorUserId, now, token);
        // Paid quotations of cancelled work give back their reserved disaster support (never consumed).
        foreach (var paid in (await data.ListQuotationsAsync(request.Id, true, token)).Where(q => q.Status == QuotationStatuses.Paid && q.DisasterSupportAmount > 0))
        {
            var claim = await data.FindClaimForRequestAsync(request.Id, true, token);
            var term = claim?.SubscriptionId is { } id ? await data.FindSubscriptionAsync(id, true, token) : null;
            if (claim is not null && term is not null) AfterSalesWorkflow.Release(data, claim, term, paid.DisasterSupportAmount, now);
            paid.Status = QuotationStatuses.Cancelled;
            paid.UpdatedAt = now;
            paid.Revision++;
        }
        await AfterSalesWorkflow.CloseTasksAsync(data, request.Id, now, token);
        if (request.MaintenanceEntitlementId is { } entitlementId && await data.FindEntitlementAsync(entitlementId, true, token) is { } entitlement
            && entitlement.CurrentRequestId == request.Id)
        {
            entitlement.Status = EntitlementStatuses.Available;
            entitlement.CurrentRequestId = null;
            entitlement.UpdatedAt = now;
            entitlement.Revision++;
        }
    }

    /// <summary>Loads the request tracked, checks the revision when given, applies <paramref name="change"/> and commits.</summary>
    /// <summary>Business V3 role ownership: null when the actor is an active holder of <paramref name="role"/>.</summary>
    private async Task<OperationResult<bool>?> RoleProblemAsync(Guid userId, string role, CancellationToken token)
        => await data.IsActiveUserWithRoleAsync(userId, role, token) ? null
            : OperationResult<bool>.Fail(AfterSalesErrorCodes.RoleNotAuthorized, $"Only an active {role} can perform this step.");

    private async Task<OperationResult<ServiceRequestView>> MutateAsync(Guid requestId, int? expectedRevision,
        Func<ServiceRequest, DateTimeOffset, CancellationToken, Task<OperationResult<bool>>> change, CancellationToken cancellationToken)
    {
        try
        {
            var result = await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                var request = await data.FindRequestAsync(requestId, true, token);
                if (request is null) return (OperationResult<bool>.Fail(AfterSalesErrorCodes.RequestNotFound, "Request was not found."), false);
                if (expectedRevision is { } expected && request.Revision != expected) return (Stale<bool>(request.Revision), false);
                var outcome = await change(request, time.GetUtcNow(), token);
                if (!outcome.Succeeded) return (outcome, false);
                await data.SaveChangesAsync(token);
                return (outcome, true);
            }, cancellationToken);
            return result.Succeeded ? await ViewAsync(requestId, cancellationToken) : result.As<ServiceRequestView>();
        }
        catch (PersistenceConflictException)
        {
            return Fail(AfterSalesErrorCodes.StaleRevision, "The request changed meanwhile. Reload and try again.");
        }
    }

    private async Task<OperationResult<ServiceRequestView>> ViewAsync(Guid requestId, CancellationToken token)
        => OperationResult<ServiceRequestView>.Ok(await views.RequestAsync((await data.FindRequestAsync(requestId, false, token))!, forStaff: true, token));

    private static OperationResult<bool> Bad(string message) => OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, message);
    /// <summary>A technician cash receipt of this request waits for review (2026-11-27): review it first, the collected cash must not be lost.</summary>
    private static OperationResult<bool> EquipmentOffSite()
        => OperationResult<bool>.Fail(AfterSalesErrorCodes.EquipmentOffSite,
            "Devices of this request are off site (or their pickup is waiting for the customer's acknowledgment): return and reinstall them first.");

    private static OperationResult<bool> CashUnderReview() => OperationResult<bool>.Fail(Payments.CashReceiptErrorCodes.UnderReview,
        "A cash receipt sent before Business V4 is still open for this payment: the assigned technician confirms the cash received (which closes it) before the cash choice changes.");
    private static OperationResult<T> Stale<T>(int revision)
        => OperationResult<T>.Fail(AfterSalesErrorCodes.StaleRevision, "The request changed meanwhile. Reload and try again.", new { currentRevision = revision });
    private static OperationResult<ServiceRequestView> Fail(string code, string message, object? details = null) => OperationResult<ServiceRequestView>.Fail(code, message, details);
    private static OperationResult<ServiceRequestView> NotFound() => Fail(AfterSalesErrorCodes.RequestNotFound, "Request was not found.");
}
