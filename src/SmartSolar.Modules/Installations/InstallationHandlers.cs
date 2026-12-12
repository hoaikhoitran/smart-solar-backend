using SmartSolar.Modules.Common.Time;
using SmartSolar.Modules.Common.Notifications;
using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Scheduling.Contracts.Persistence;
using SmartSolar.Modules.Scheduling.Domain;
using SmartSolar.Modules.Scheduling.Services;
using SmartSolar.Modules.Scheduling.Zones;

namespace SmartSolar.Modules.Installations;

/// <summary>
/// One registration entry: a serialised device (<paramref name="SerialNumber"/> set, <paramref name="Quantity"/> null or 1) or a lot of
/// <paramref name="Quantity"/> identical units of catalog product <paramref name="ProductId"/> confirmed by count (no serial number).
/// </summary>
public sealed record AssetInput(string AssetType, Guid? ProductId, string Manufacturer, string Model, string? SerialNumber, string? PositionCode, int? WarrantyMonths,
    int? Quantity = null)
{
    /// <summary>True when the entry confirms a count instead of naming a serial number.</summary>
    public bool IsLot => string.IsNullOrWhiteSpace(SerialNumber);

    /// <summary>Units the entry stands for (a serialised device is one unit).</summary>
    public int Units => Quantity ?? 1;
}
public sealed record ChecklistUpdate(bool IsRequired, string Status, Guid? EvidenceFileId, string? Note);

/// <summary>
/// Manager (re)assignment of the responsible technician for an interval. <see cref="Reason"/> is required for a reassignment or
/// reschedule, and for a cross-zone technician together with <see cref="CrossZoneAuthorized"/> = true.
/// </summary>
/// <param name="ScheduleProposalId">Set by the schedule confirmation (the technician-agreed date); null for a Manager/Admin assignment, which supersedes
/// any live technician schedule of the contract.</param>
public sealed record AssignTechnicianInput(Guid TechnicianUserId, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string? Reason, int ExpectedRevision,
    bool CrossZoneAuthorized = false, Guid? ScheduleProposalId = null);

public sealed class InstallationOptions
{
    public const string SectionName = "Installation";
    public int MaxPlanningHorizonDays { get; set; } = 365;

    /// <summary>Bootstrap default of <c>installation.maxAssignmentDays</c> (longest assignment, in local calendar days touched); read from the settings.</summary>
    public int MaxAssignmentDays { get; set; } = 14;

    /// <summary>A completion report needs at least one registered panel and one inverter.</summary>
    public bool RequirePanelAndInverterAssets { get; set; } = true;

    /// <summary>
    /// Required legal-document codes for which an approved applicability rule allows a Manager to record NOT_APPLICABLE (with a reason and a
    /// verified supporting document). Empty by default: no legal exemption rule has been approved, so every document the survey requires must be
    /// satisfied. Only add a code here when the exemption condition has been approved. (Which documents a site needs is the technician's survey
    /// assessment, <see cref="DefaultInstallationPlan.RequiredDocuments"/>.)
    /// </summary>
    public string[] ExemptiblePrerequisiteCodes { get; set; } = [];
}

/// <summary>
/// Installation project use cases with one responsible technician. Managers create projects from PAID contracts,
/// assign/reassign/reschedule the technician (shared eligibility, technician locks, buffer), cancel before work
/// starts and keep the pre-start checklist. The responsible technician accepts or declines, starts, adds verified
/// photo evidence and assets and reports completion. The customer accepts (handover) or requests rework.
/// Every transition is revision-checked inside one transaction and audited; every response is scoped to the caller's role.
/// </summary>
public sealed partial class InstallationHandlers(
    IInstallationUnitOfWork unitOfWork,
    ISchedulingUnitOfWork scheduling,
    InstallationSchedulePlanner planner,
    FileService files,
    WorkingCalendar calendar,
    InstallationOptions options,
    TimeProvider time,
    IInstallationAcceptanceHook? acceptanceHook = null,
    Warranty.IWarrantyUnitOfWork? warranty = null)
{
    /// <summary>Change outcome meaning "already in the requested state": success without a write.</summary>
    private const string Noop = "NOOP";

    /// <summary>Internal outcome of an assignment whose survey-hold re-home plan grew under the locks: roll back and retry.</summary>
    private const string RehomeRetry = "REHOME_RETRY";

    /// <summary>Internal outcome: the site's zone changed before the FOR SHARE lock was taken; re-plan with the new zone.</summary>
    private const string CoverageRetry = "COVERAGE_RETRY";

    /// <summary>Internal: a concurrent request with the same idempotency key committed first (unique index); the caller decides replay or conflict.</summary>
    private const string RequestKeyRace = "REQUEST_KEY_RACE";

    /// <summary>Bound on re-reads of a site coverage that keeps changing between the pre-read and the area locks.</summary>
    private const int CoverageAttempts = 3;

    // ================================================================== Manager / Admin

    public Task<IReadOnlyList<PaidContractSource>> ListReadyContractsAsync(CancellationToken cancellationToken)
        => unitOfWork.ListPaidContractsWithoutProjectAsync(cancellationToken);

    /// <summary>
    /// Contract ready for installation (legacy: PAID; 30/70: deposit verified + paper signed) → PENDING_ASSIGNMENT (one project per contract; unique
    /// index backstop). <paramref name="managerUserId"/> null = created by the system when a ready contract has a technician-agreed schedule (<paramref name="actorUserId"/> = that technician, recorded on the event).
    /// </summary>
    public async Task<OperationResult<InstallationStaffView>> CreateProjectAsync(Guid? managerUserId, Guid contractId, CancellationToken cancellationToken,
        Guid? actorUserId = null)
    {
        var actor = managerUserId ?? actorUserId ?? throw new ArgumentException("A project is created by a Manager/Admin or for a technician-agreed schedule.");
        // Business V3: staff-created projects are Admin dispatch (the technician-agreed schedule path creates its own).
        if (managerUserId is { } staff && await Warranty.ActorRoles.RequireAsync(warranty, staff, Identity.Constants.RoleCodes.Admin, cancellationToken) is { } forbidden)
            return forbidden.As<InstallationStaffView>();
        var contract = await unitOfWork.GetContractAsync(contractId, cancellationToken);
        if (contract is null) return OperationResult<InstallationStaffView>.Fail(InstallationErrorCodes.ContractNotFound, "Contract was not found.");
        // The legal documents this site needs come from the technician's survey (every document when the survey did not assess them).
        var requiredDocuments = DefaultInstallationPlan.RequiredDocuments((await unitOfWork.GetSurveyConclusionAsync(contract.SurveyRequestId, cancellationToken))?.Permits);
        // Explicit readiness: a legacy contract fully PAID, or a 30/70 contract signed on paper after its verified deposit (100% is not required).
        if (!contract.ReadyForInstallation)
            return OperationResult<InstallationStaffView>.Fail(InstallationErrorCodes.ContractNotPaid, contract.PaymentPlan is null
                ? "Installation starts only after the full payment is verified."
                : "Installation starts once the contract is signed by both parties and the deposit (30%) is verified.");

        var coverage = await scheduling.GetSiteCoverageAsync(contract.PropertySiteId, cancellationToken);
        var projectId = Guid.NewGuid();
        for (var attempt = 0; attempt < CoverageAttempts; attempt++)
        {
            var locked = coverage;
            bool created;
            try
            {
                created = await unitOfWork.ExecuteInTransactionAsync<bool>(async token =>
                {
                    // The site lock serialises with a site location change; the FOR SHARE zone lock (same as booking and
                    // assignment) with a zone deactivation or commune removal, which then either sees this project (and refuses) or commits first.
                    await scheduling.LockPropertySiteAsync(contract.PropertySiteId, token);
                    await scheduling.LockZonesAsync(locked.ZoneIds, shared: true, token);
                    var inLock = await scheduling.GetSiteCoverageAsync(contract.PropertySiteId, token);
                    // The zone changed before the locks were taken: retry with the new zone locked.
                    if (!SameZone(inLock, locked))
                    {
                        coverage = inLock;
                        return (false, false);
                    }
                    var now = time.GetUtcNow();
                    unitOfWork.Add(new InstallationProject
                    {
                        Id = projectId, ContractId = contractId, SurveyRequestId = contract.SurveyRequestId, CustomerUserId = contract.CustomerUserId,
                        PropertySiteId = contract.PropertySiteId, ManagerUserId = managerUserId, Status = InstallationStatuses.PendingAssignment,
                        OperationalZoneId = inLock.Zone?.Id, CreatedAt = now, UpdatedAt = now,
                    });
                    // No Manager readiness checklist any more (2026-12-12): only the legal documents, required as the survey assessed them.
                    foreach (var (code, title) in DefaultInstallationPlan.Checklist)
                        unitOfWork.Add(new InstallationChecklistItem { Id = Guid.NewGuid(), ProjectId = projectId, Code = code, Title = title,
                            IsRequired = requiredDocuments.Contains(code), Status = ChecklistStatuses.Pending });
                    Event(projectId, InstallationEventTypes.ProjectCreated, actor, null, InstallationStatuses.PendingAssignment,
                        managerUserId is null ? $"contract {contract.ContractNumber}; created automatically: paid with an agreed installation schedule" : $"contract {contract.ContractNumber}", now);
                    await unitOfWork.SaveChangesAsync(token);
                    return (true, true);
                }, cancellationToken);
            }
            catch (PersistenceConflictException)
            {
                return OperationResult<InstallationStaffView>.Fail(InstallationErrorCodes.ProjectExists, "An installation project already exists for this contract.");
            }
            if (created) return OperationResult<InstallationStaffView>.Ok(await StaffViewAsync(projectId, cancellationToken));
        }
        return OperationResult<InstallationStaffView>.Fail(InstallationErrorCodes.StaleRevision, "The site's operational zone kept changing. Try again.");
    }

    public async Task<IReadOnlyList<InstallationProjectSummary>> ListProjectsAsync(string? status, CancellationToken cancellationToken)
        => await SummariesAsync(await unitOfWork.ListProjectsAsync(status, cancellationToken), cancellationToken);

    /// <summary>One page of projects (SQL paging; newest first). Same items as <see cref="ListProjectsAsync"/>.</summary>
    public async Task<Common.Paging.PagedResult<InstallationProjectSummary>> PageProjectsAsync(string? status, Common.Paging.PageRequest page, CancellationToken cancellationToken)
    {
        var (rows, total) = await unitOfWork.PageProjectsAsync(status, page.Skip, page.PageSize, cancellationToken);
        return page.Result(await SummariesAsync(rows, cancellationToken), total);
    }

    private async Task<IReadOnlyList<InstallationProjectSummary>> SummariesAsync(IReadOnlyList<InstallationProject> projects, CancellationToken cancellationToken)
    {
        if (projects.Count == 0) return [];
        // One lookup for the whole list / page: responsible technicians and customers together (no per-row query).
        var names = await unitOfWork.GetUserNamesAsync(projects.Where(p => p.ResponsibleTechnicianUserId is not null).Select(p => p.ResponsibleTechnicianUserId!.Value)
            .Concat(projects.Select(p => p.CustomerUserId)).Distinct().ToList(), cancellationToken);
        return projects.Select(p => new InstallationProjectSummary(p.Id, p.ContractId, p.Status, p.ResponsibleTechnicianUserId,
            p.ResponsibleTechnicianUserId is { } t ? names.GetValueOrDefault(t) : null, p.TechnicianAcceptedAt is not null,
            Local(p.ScheduledStartsAt), Local(p.ScheduledEndsAt), p.OperationalZoneId, p.CreatedAt, p.Revision,
            names.GetValueOrDefault(p.CustomerUserId) ?? "")).ToList();
    }

    public async Task<OperationResult<InstallationStaffView>> GetForManagerAsync(Guid projectId, CancellationToken cancellationToken)
        => await unitOfWork.FindProjectAsync(projectId, false, cancellationToken) is null
            ? NotFound<InstallationStaffView>()
            : OperationResult<InstallationStaffView>.Ok(await StaffViewAsync(projectId, cancellationToken));

    /// <summary>
    /// Members of the site's operational zone first, then every other technician flagged <c>crossZone</c> (manual cross-zone dispatch:
    /// only the zone rule is skipped for them), each with whether they can take the interval (no booking is made). A site whose commune
    /// has no active zone lists only cross-zone candidates; SITE_LOCATION_REQUIRED / ZONE_NOT_SERVICEABLE still refuse.
    /// </summary>
    public async Task<OperationResult<IReadOnlyList<InstallationCandidateView>>> GetCandidatesAsync(Guid projectId, DateTimeOffset startsAt, DateTimeOffset endsAt,
        CancellationToken cancellationToken)
    {
        if (await planner.ValidateIntervalAsync(startsAt, endsAt, time.GetUtcNow(), cancellationToken) is { } invalid)
            return OperationResult<IReadOnlyList<InstallationCandidateView>>.Fail(InstallationErrorCodes.InvalidSchedule, invalid);
        var project = await unitOfWork.FindProjectAsync(projectId, false, cancellationToken);
        if (project is null) return NotFound<IReadOnlyList<InstallationCandidateView>>();
        var coverage = await CoverageAsync(project, cancellationToken, allowNoZone: true);
        if (!coverage.Succeeded) return coverage.As<IReadOnlyList<InstallationCandidateView>>();
        var zoneIds = coverage.Value!.ZoneIds;
        var current = await unitOfWork.GetCurrentAssignmentAsync(projectId, false, cancellationToken);
        var members = await scheduling.ListZoneMemberIdsAsync(zoneIds, cancellationToken);
        var others = (await scheduling.ListTechniciansAsync(null, cancellationToken)).Select(t => t.UserId).Except(members).ToList();
        var candidates = new List<InstallationCandidateView>(await planner.CandidatesAsync(members, startsAt, endsAt, zoneIds, Ignore(current), cancellationToken));
        candidates.AddRange(await planner.CandidatesAsync(others, startsAt, endsAt, null, Ignore(current), cancellationToken));
        return OperationResult<IReadOnlyList<InstallationCandidateView>>.Ok(candidates);
    }

    /// <summary>
    /// Assign, reassign or reschedule the responsible technician (PENDING_ASSIGNMENT, PENDING_TECHNICIAN_ACCEPTANCE, SCHEDULED →
    /// PENDING_TECHNICIAN_ACCEPTANCE; IN_PROGRESS/REWORK_REQUIRED keep their status). The previous current assignment becomes
    /// REPLACED and the new one is PENDING until the technician accepts. Eligibility is checked, then re-checked under the
    /// technician locks; the exclusion constraint is the database backstop.
    /// </summary>
    /// <param name="systemInitiated">True only for the technician-agreed installation schedule (existing flow); every staff call is Admin dispatch.</param>
    public async Task<OperationResult<InstallationStaffView>> AssignAsync(Guid managerUserId, Guid projectId, AssignTechnicianInput input, CancellationToken cancellationToken,
        bool systemInitiated = false)
    {
        if (!systemInitiated && await Warranty.ActorRoles.RequireAsync(warranty, managerUserId, Identity.Constants.RoleCodes.Admin, cancellationToken) is { } forbidden)
            return forbidden.As<InstallationStaffView>();
        var startsAt = input.StartsAt.ToUniversalTime();
        var endsAt = input.EndsAt.ToUniversalTime();
        if (await planner.ValidateIntervalAsync(startsAt, endsAt, time.GetUtcNow(), cancellationToken) is { } invalid)
            return OperationResult<InstallationStaffView>.Fail(InstallationErrorCodes.InvalidSchedule, invalid);
        var project = await unitOfWork.FindProjectAsync(projectId, false, cancellationToken);
        if (project is null) return NotFound<InstallationStaffView>();
        if (project.Revision != input.ExpectedRevision)
            return OperationResult<InstallationStaffView>.Fail(InstallationErrorCodes.StaleRevision, "The project changed meanwhile. Reload and try again.",
                new { currentRevision = project.Revision });
        if (!InstallationStatuses.IsAssignable(project.Status))
            return OperationResult<InstallationStaffView>.Fail(InstallationErrorCodes.InvalidState, $"A {project.Status} project cannot be (re)assigned.");
        var current = await unitOfWork.GetCurrentAssignmentAsync(projectId, false, cancellationToken);
        var reason = Trim(input.Reason, 500);
        if ((current is not null || InstallationStatuses.IsStarted(project.Status)) && reason is null)
            return OperationResult<InstallationStaffView>.Fail(InstallationErrorCodes.ReasonRequired, "A reason is required to reassign or reschedule.");
        // Nothing to change — unless the current assignment's time was released by a completion report (rework needs a fresh assignment).
        if (current is not null && current.TechnicianUserId == input.TechnicianUserId && current.StartsAt == startsAt && current.EndsAt == endsAt
            && current.WorkReportedAt is null)
            return OperationResult<InstallationStaffView>.Ok(await StaffViewAsync(projectId, cancellationToken));

        var coverage = await CoverageAsync(project, cancellationToken, allowNoZone: true);
        if (!coverage.Succeeded) return coverage.As<InstallationStaffView>();
        var areas = coverage.Value!;
        // Manual cross-zone dispatch: a technician outside the site's zone needs an explicit authorization with a reason; it skips ONLY the
        // zone rule (account, scheduling flag, working hours, leave, buffer/overlap, existing assignments and the locks still apply).
        var crossZone = !await MemberOfAsync(input.TechnicianUserId, areas, cancellationToken);
        // Not a technician at all: the eligibility check below reports TECHNICIAN_INACTIVE (no authorization would help).
        var isTechnician = (await scheduling.GetTechnicianAsync(input.TechnicianUserId, cancellationToken)) is { HasTechnicianRole: true };
        if (crossZone && isTechnician && (!input.CrossZoneAuthorized || reason is null))
            return OperationResult<InstallationStaffView>.Fail(InstallationErrorCodes.CrossZoneAuthorizationRequired,
                "The technician is not a member of the site's operational zone: set crossZoneAuthorized = true and give a reason.",
                new { technicianUserId = input.TechnicianUserId });
        var (name, ineligible, plan) = await planner.CheckAsync(input.TechnicianUserId, startsAt, endsAt, crossZone ? null : areas.ZoneIds, Ignore(current), cancellationToken);
        if (ineligible is not null) return Ineligible<InstallationStaffView>(input.TechnicianUserId, name, ineligible);

        var extraLocks = new HashSet<Guid>();
        var coverageRetries = 0;
        OperationResult<bool> result = Fail(InstallationErrorCodes.StaleRevision, "The project changed meanwhile. Reload and try again.");
        for (var attempt = 0; attempt < 4 + CoverageAttempts; attempt++)
        {
            // The technician's own pending survey holds in the interval are handed to the other technicians who could take them: lock those too.
            var locks = new HashSet<Guid>(extraLocks) { input.TechnicianUserId };
            if (current is not null) locks.Add(current.TechnicianUserId);
            locks.UnionWith(plan!.CandidateTechnicianIds);
            var planned = plan;
            var lockedAreas = areas;
            result = await MutateAsync(projectId, input.ExpectedRevision, locks, async (p, now, token) =>
            {
                if (!InstallationStatuses.IsAssignable(p.Status)) return Fail(InstallationErrorCodes.InvalidState, $"A {p.Status} project cannot be (re)assigned.");
                var fresh = await unitOfWork.GetCurrentAssignmentAsync(projectId, true, token);
                if (fresh?.Id != current?.Id) return Fail(InstallationErrorCodes.StaleRevision, "The project changed meanwhile. Reload and try again.");
                // Site lock (vs a site location change), then FOR SHARE on the zone (vs deactivation / commune removal); the coverage
                // read under those locks is the one written. When it differs from the planned zone, re-plan with the new zone locked.
                await scheduling.LockPropertySiteAsync(p.PropertySiteId, token);
                await scheduling.LockZonesAsync(lockedAreas.ZoneIds, shared: true, token);
                var inLock = await scheduling.GetSiteCoverageAsync(p.PropertySiteId, token);
                if (!SameZone(inLock, lockedAreas) || !(inLock.Status == CoverageStatuses.Covered || (crossZone && inLock.Status == CoverageStatuses.NoZoneCoverage)))
                {
                    areas = inLock;
                    return Fail(CoverageRetry, "retry with the new zone");
                }
                var (_, again, freshPlan) = await planner.CheckAsync(input.TechnicianUserId, startsAt, endsAt, crossZone ? null : inLock.ZoneIds, Ignore(fresh), token);
                if (again is not null) return OperationResult<bool>.Fail(again, IneligibleMessage(again), new { technicianUserId = input.TechnicianUserId });

                // The assignment being replaced leaves its technician in this transaction, so that technician may take over a hold.
                var (status, session) = await planner.Rehoming.DetachForRehomeAsync(planned, freshPlan!, locks, input.TechnicianUserId, Ignore(fresh), now, token);
                if (status == AppointmentAssignmentService.RehomeStatus.Retry)
                {
                    extraLocks.UnionWith(freshPlan!.CandidateTechnicianIds);
                    plan = freshPlan;
                    return Fail(RehomeRetry, "retry with more technicians locked");
                }
                if (status == AppointmentAssignmentService.RehomeStatus.Conflict)
                    return OperationResult<bool>.Fail(EligibilityReasons.ScheduleConflict,
                        "The technician has a pending survey appointment in this interval that no other technician can take over.",
                        new { technicianUserId = input.TechnicianUserId });

                var from = p.Status;
                if (fresh is not null)
                {
                    fresh.Status = AssignmentStatuses.Replaced;
                    fresh.ClosedAt = now;
                }
                p.ResponsibleTechnicianUserId = input.TechnicianUserId;
                p.TechnicianAcceptedAt = null;
                p.ScheduledStartsAt = startsAt;
                p.ScheduledEndsAt = endsAt;
                p.PlannedStartDate = calendar.LocalDateOf(startsAt);
                p.PlannedEndDate = calendar.LocalDateOf(endsAt.AddTicks(-1));
                p.OperationalZoneId = inLock.Zone?.Id;
                Guid? authorization = null;
                if (crossZone)
                {
                    var record = new Scheduling.Dispatch.CrossZoneAuthorization
                    {
                        Id = Guid.NewGuid(), InstallationProjectId = projectId, TechnicianUserId = input.TechnicianUserId, TargetZoneId = inLock.Zone?.Id,
                        Reason = reason!, AuthorizedByUserId = managerUserId, AuthorizedAt = now,
                    };
                    unitOfWork.Add(record);
                    authorization = record.Id;
                }
                if (!InstallationStatuses.IsStarted(p.Status)) p.Status = InstallationStatuses.PendingTechnicianAcceptance;
                // The project revision guard and the release of the old assignment go first (frees the unique index and the exclusion).
                await unitOfWork.SaveChangesAsync(token);

                unitOfWork.Add(new InstallationAssignment
                {
                    Id = Guid.NewGuid(), ProjectId = projectId, TechnicianUserId = input.TechnicianUserId, StartsAt = startsAt, EndsAt = endsAt,
                    Status = AssignmentStatuses.Pending, AssignedByUserId = managerUserId, AssignedAt = now, AssignmentReason = reason,
                });
                var type = fresh is null ? InstallationEventTypes.TechnicianAssigned
                    : fresh.TechnicianUserId == input.TechnicianUserId ? InstallationEventTypes.Rescheduled : InstallationEventTypes.TechnicianReassigned;
                var detail = fresh is null || fresh.TechnicianUserId == input.TechnicianUserId
                    ? $"technician {input.TechnicianUserId}; {startsAt:O} – {endsAt:O}; {reason}"
                    : $"technician {fresh.TechnicianUserId} → {input.TechnicianUserId}; {startsAt:O} – {endsAt:O}; {reason}";
                if (authorization is { } authorizationId) detail = $"{detail}; cross-zone authorization {authorizationId}";
                if (session!.MovedHoldIds.Count > 0) detail = Trim($"{detail}; survey holds re-homed: {session.MovedHoldIds.Count}", 1000);
                Event(projectId, type, managerUserId, from, p.Status, detail, now);
                // A Manager/Admin decision replaces the technician-agreed schedule (kept as history).
                if (input.ScheduleProposalId is null)
                    await InstallationScheduleHandlers.ReleaseLiveAsync(unitOfWork, p.ContractId, managerUserId, $"SUPERSEDED: Manager/Admin assignment; {reason}", false, now, token);
                await unitOfWork.SaveChangesAsync(token);
                // The survey holds get their new holders (HOLD_MOVED events) in the same transaction.
                await planner.Rehoming.AttachAsync(session, input.TechnicianUserId, managerUserId, now, token);
                return OperationResult<bool>.Ok(true);
            }, cancellationToken);
            if (result.ErrorCode == CoverageRetry)
            {
                if (++coverageRetries >= CoverageAttempts) break;
                if (CoverageFailure<InstallationStaffView>(areas, allowNoZone: true) is { } coverageFailure) return coverageFailure;
                if (!crossZone && !await MemberOfAsync(input.TechnicianUserId, areas, cancellationToken))
                    return OperationResult<InstallationStaffView>.Fail(InstallationErrorCodes.CrossZoneAuthorizationRequired,
                        "The site's operational zone changed and the technician is not a member of it: set crossZoneAuthorized = true and give a reason.",
                        new { technicianUserId = input.TechnicianUserId });
                (name, ineligible, plan) = await planner.CheckAsync(input.TechnicianUserId, startsAt, endsAt, crossZone ? null : areas.ZoneIds, Ignore(current), cancellationToken);
                if (ineligible is not null) return Ineligible<InstallationStaffView>(input.TechnicianUserId, name, ineligible);
                continue;
            }
            if (result.ErrorCode != RehomeRetry) break;
        }
        if (result.ErrorCode == RehomeRetry) result = Fail(InstallationErrorCodes.StaleRevision, "The technician's schedule kept changing. Reload and try again.");
        if (result.ErrorCode == CoverageRetry) result = Fail(InstallationErrorCodes.StaleRevision, "The site's operational zone kept changing. Reload and try again.");
        return await ThenAsync(result, () => StaffViewAsync(projectId, cancellationToken));
    }

    /// <summary>PENDING_ASSIGNMENT / PENDING_TECHNICIAN_ACCEPTANCE / SCHEDULED → CANCELLED (reason required). The contract and payment are untouched.</summary>
    public async Task<OperationResult<InstallationStaffView>> CancelAsync(Guid managerUserId, Guid projectId, int expectedRevision, string? reason, CancellationToken cancellationToken)
    {
        if (await Warranty.ActorRoles.RequireAsync(warranty, managerUserId, Identity.Constants.RoleCodes.Admin, cancellationToken) is { } forbidden) return forbidden.As<InstallationStaffView>();
        var why = Trim(reason, 500);
        if (why is null) return OperationResult<InstallationStaffView>.Fail(InstallationErrorCodes.ReasonRequired, "A cancellation reason is required.");
        var result = await MutateAsync(projectId, expectedRevision, null, async (p, now, token) =>
        {
            if (p.Status == InstallationStatuses.Cancelled) return OperationResult<bool>.Fail(Noop, "already cancelled");
            if (!InstallationStatuses.IsCancellable(p.Status))
                return Fail(InstallationErrorCodes.InvalidState, "Only projects that have not started can be cancelled.");
            var from = p.Status;
            if (await unitOfWork.GetCurrentAssignmentAsync(projectId, true, token) is { } current)
            {
                current.Status = AssignmentStatuses.Cancelled;
                current.ClosedAt = now;
            }
            p.Status = InstallationStatuses.Cancelled;
            p.CancelledAt = now;
            p.CancellationReason = why;
            unitOfWork.AddNotification(p.CustomerUserId, CustomerNotificationTypes.InstallationCancelled, $"Your installation project was cancelled: {why}", now);
            p.ResponsibleTechnicianUserId = null;
            p.TechnicianAcceptedAt = null;
            Event(projectId, InstallationEventTypes.ProjectCancelled, managerUserId, from, p.Status, why, now);
            await InstallationScheduleHandlers.ReleaseLiveAsync(unitOfWork, p.ContractId, managerUserId, $"INSTALLATION_CANCELLED: {why}", false, now, token);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return await ThenAsync(result, () => StaffViewAsync(projectId, cancellationToken));
    }

    /// <summary>
    /// Manager/Admin: awaiting internal acceptance (stored PENDING_CUSTOMER_ACCEPTANCE) → REWORK_REQUIRED (the report is incomplete or the result
    /// is not acceptable). The pending acceptance round is closed as REWORK_REQUESTED with the manager as decider and the reason, so the next
    /// completion report needs new evidence. The Manager coordinates rework but never accepts: only the customer accepts
    /// (<see cref="DecideAcceptanceAsync"/>).
    /// </summary>
    public async Task<OperationResult<InstallationStaffView>> ReturnToReworkAsync(Guid managerUserId, Guid projectId, int expectedRevision, string? reason,
        CancellationToken cancellationToken)
    {
        if (await Warranty.ActorRoles.RequireAsync(warranty, managerUserId, Identity.Constants.RoleCodes.Manager, cancellationToken) is { } forbidden) return forbidden.As<InstallationStaffView>();
        var why = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (why is null) return OperationResult<InstallationStaffView>.Fail(InstallationErrorCodes.ReasonRequired, "A reason is required to return the installation to rework.");
        if (why.Length > 500) return OperationResult<InstallationStaffView>.Fail(CommonErrorCodes.ValidationFailed, "The reason must be at most 500 characters.");
        var result = await MutateAsync(projectId, expectedRevision, null, async (p, now, token) =>
        {
            if (p.Status != InstallationStatuses.PendingCustomerAcceptance)
                return Fail(InstallationErrorCodes.InvalidState, "Only an installation waiting for its acceptance can be returned to rework.");
            var pending = (await unitOfWork.GetAcceptancesAsync(projectId, true, token)).SingleOrDefault(a => a.Decision == AcceptanceDecisions.Pending);
            if (pending is null) return Fail(InstallationErrorCodes.InvalidState, "There is no pending completion report.");
            pending.Decision = AcceptanceDecisions.ReworkRequested;
            pending.DecidedByUserId = managerUserId;
            pending.DecidedByRole = "MANAGER";
            pending.DecidedAt = now;
            pending.Reason = why;
            var from = p.Status;
            p.Status = InstallationStatuses.ReworkRequired;
            Event(projectId, InstallationEventTypes.ReturnedToRework, managerUserId, from, p.Status, $"round {pending.Round}: {why}", now);
            unitOfWork.AddNotification(p.CustomerUserId, CustomerNotificationTypes.InstallationReworkRequired,
                $"SmartSolar returned the completion report of your installation for rework: {why} A new completion report will follow.", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return await ThenAsync(result, () => StaffViewAsync(projectId, cancellationToken));
    }

    public async Task<OperationResult<InstallationStaffView>> UpdateChecklistItemAsync(Guid managerUserId, Guid projectId, Guid itemId, int revision, ChecklistUpdate update, CancellationToken cancellationToken)
    {
        if (await Warranty.ActorRoles.RequireAsync(warranty, managerUserId, Identity.Constants.RoleCodes.Manager, cancellationToken) is { } forbidden) return forbidden.As<InstallationStaffView>();
        var status = update.Status?.Trim().ToUpperInvariant();
        if (status is not (ChecklistStatuses.Pending or ChecklistStatuses.Satisfied or ChecklistStatuses.NotApplicable))
            return OperationResult<InstallationStaffView>.Fail(CommonErrorCodes.ValidationFailed, "Status must be PENDING, SATISFIED or NOT_APPLICABLE.");
        // SATISFIED is the staff member's confirmation (2026-12-10): a document is optional, but a supplied one must be a verified project document.
        if (status is ChecklistStatuses.Satisfied or ChecklistStatuses.NotApplicable && update.EvidenceFileId is { } documentId)
        {
            // Business V3: an attachment of this project's verified on-site survey is reused as is (no duplicate upload); anything else is a project document.
            var project = await unitOfWork.FindProjectAsync(projectId, false, cancellationToken);
            var surveyFile = project is not null && (await unitOfWork.ListSurveyEvidenceAsync(project.SurveyRequestId, cancellationToken)).Any(e => e.FileId == documentId);
            if (!surveyFile)
            {
                var verified = await files.RequireVerifiedAsync([documentId], FilePurposes.ProjectDocument, null, cancellationToken);
                if (!verified.Succeeded) return verified.As<InstallationStaffView>();
            }
        }
        var result = await MutateAsync(projectId, revision, null, async (project, now, token) =>
        {
            if (InstallationStatuses.IsFinal(project.Status)) return Fail(InstallationErrorCodes.InvalidState, $"{project.Status} projects are final.");
            // The checklist is what the start was based on: once work started it is history and is not rewritten.
            if (project.StartedAt is not null) return Fail(InstallationErrorCodes.InvalidState, "The prerequisites are frozen once the installation started.");
            var item = (await unitOfWork.GetChecklistAsync(projectId, true, token)).FirstOrDefault(i => i.Id == itemId);
            if (item is null) return Fail(InstallationErrorCodes.ChecklistItemNotFound, "Checklist item was not found.");
            // A legal document the technician's survey requires for this site stays required (it is not waived on the checklist).
            var mandatory = DefaultInstallationPlan.RequiredDocuments((await unitOfWork.GetSurveyConclusionAsync(project.SurveyRequestId, token))?.Permits)
                .Contains(item.Code);
            if (mandatory && !update.IsRequired)
                return Fail(InstallationErrorCodes.PrerequisiteMandatory,
                    $"{item.Code} is required by the site survey and stays required; record an authorized exemption as NOT_APPLICABLE instead.");
            // A prerequisite is never waived silently: dropping a requirement or declaring it not applicable needs the reason in the note.
            var waived = (item.IsRequired && !update.IsRequired) || (status == ChecklistStatuses.NotApplicable && item.Status != ChecklistStatuses.NotApplicable);
            if (waived && string.IsNullOrWhiteSpace(update.Note))
                return Fail(InstallationErrorCodes.WaiverReasonRequired, $"Explain in the note why {item.Code} is not required / not applicable.");
            // A mandatory prerequisite is exempted only under an approved applicability rule and with a supporting document: a note alone
            // is not a legal authorization.
            if (mandatory && status == ChecklistStatuses.NotApplicable)
            {
                if (!options.ExemptiblePrerequisiteCodes.Contains(item.Code, StringComparer.Ordinal))
                    return OperationResult<bool>.Fail(InstallationErrorCodes.ExemptionNotAuthorized,
                        $"No approved exemption rule allows {item.Code} to be not applicable; it must be satisfied with a verified document.",
                        new { code = item.Code });
                if (update.EvidenceFileId is null)
                    return Fail(InstallationErrorCodes.ExemptionEvidenceRequired, $"Attach the verified document that supports the exemption of {item.Code}.");
            }
            item.IsRequired = mandatory || update.IsRequired;
            item.Status = status!;
            item.EvidenceFileId = status is ChecklistStatuses.Satisfied or ChecklistStatuses.NotApplicable ? update.EvidenceFileId : null;
            item.Note = Trim(update.Note, 1000);
            item.VerifiedByUserId = status == ChecklistStatuses.Pending ? null : managerUserId;
            item.VerifiedAt = status == ChecklistStatuses.Pending ? null : now;
            Event(projectId, InstallationEventTypes.ChecklistUpdated, managerUserId, null, null,
                waived ? $"{item.Code}: required={item.IsRequired}, {item.Status}; waived: {Trim(update.Note, 300)}" : $"{item.Code}: required={item.IsRequired}, {item.Status}", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return await ThenAsync(result, () => StaffViewAsync(projectId, cancellationToken));
    }

    /// <summary>
    /// The responsible technician's safety check on site before the work starts (no Manager readiness decision since 2026-12-12). SAFE and matching the survey
    /// records CONFIRMED for the current accepted assignment (the start needs it). Otherwise ISSUE_REPORTED with the reason (and optional verified
    /// INSTALLATION_EVIDENCE photos): the start is refused, staff are notified, nothing in the signed contract is changed (a change affecting it goes through
    /// the contract change process) and nothing financial happens. A later re-assessment (CONFIRMED again, with a note) lifts the block. Who and when are
    /// recorded on the project and in its event history.
    /// </summary>
    public async Task<OperationResult<InstallationTechnicianView>> RecordSafetyCheckAsync(Guid technicianUserId, Guid projectId, SiteSafetyCheckInput input,
        CancellationToken cancellationToken)
    {
        var note = Trim(input.Note, 1000);
        var safe = input.SiteSafe && input.MatchesSurvey;
        if (!safe && note is null)
            return OperationResult<InstallationTechnicianView>.Fail(CommonErrorCodes.ValidationFailed, "Describe the safety issue or the difference with the survey.",
                new Dictionary<string, string[]> { ["note"] = ["Required when the site is not safe or differs from the survey (at most 1000 characters)."] });
        var photos = (input.EvidenceFileIds ?? []).Distinct().ToList();
        if (photos.Count > 10)
            return OperationResult<InstallationTechnicianView>.Fail(CommonErrorCodes.ValidationFailed, "At most 10 photos.");
        if (photos.Count > 0)
        {
            var verified = await files.RequireVerifiedAsync(photos, FilePurposes.InstallationEvidence, technicianUserId, cancellationToken);
            if (!verified.Succeeded) return verified.As<InstallationTechnicianView>();
        }
        var result = await TechnicianActionAsync(technicianUserId, projectId, null, requireAccepted: true, async (p, assignment, now, token) =>
        {
            if (p.Status != InstallationStatuses.Scheduled)
                return Fail(InstallationErrorCodes.InvalidState, "The site safety check is recorded before the installation starts (SCHEDULED projects).");
            if (safe && p.SafetyCheckStatus == SiteSafetyCheckStatuses.IssueReported && note is null)
                return OperationResult<bool>.Fail(CommonErrorCodes.ValidationFailed, "An issue was reported: describe the re-assessment that makes the site safe now.",
                    new Dictionary<string, string[]> { ["note"] = ["Required to lift a reported issue."] });
            ApplySafetyCheck(p, assignment, safe, note, technicianUserId, now);
            var detail = (note ?? "site safe and matching the survey") + (photos.Count > 0 ? $"; photos {string.Join(",", photos)}" : "");
            Event(projectId, safe ? InstallationEventTypes.SiteSafetyConfirmed : InstallationEventTypes.SiteSafetyIssueReported, technicianUserId, null, null, detail, now);
            if (!safe)
            {
                var staff = await scheduling.ListActiveUserIdsWithRolesAsync([Identity.Constants.RoleCodes.Admin], token);
                foreach (var recipient in staff.Append(p.ManagerUserId ?? Guid.Empty).Where(id => id != Guid.Empty).Distinct())
                    unitOfWork.AddNotification(recipient, InstallationEventTypes.SiteSafetyIssueReported, $"Site issue reported before the installation start: {note}", now);
            }
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return result;
    }

    private static void ApplySafetyCheck(InstallationProject p, InstallationAssignment assignment, bool safe, string? note, Guid technicianUserId, DateTimeOffset now)
    {
        p.SafetyCheckStatus = safe ? SiteSafetyCheckStatuses.Confirmed : SiteSafetyCheckStatuses.IssueReported;
        p.SafetyCheckedAt = now;
        p.SafetyCheckedByUserId = technicianUserId;
        p.SafetyCheckAssignmentId = assignment.Id;
        p.SafetyCheckNote = note;
    }

    /// <summary>
    /// Every start condition except the assignment (checked by the caller) and the project status, in one place for the start and the views:
    /// contract signed by both parties with the 30 % deposit verified (legacy: paid), the survey still valid (not NOT_FEASIBLE / NOT_SUITABLE; for contracts
    /// signed in the app also complete with its conditions confirmed), the legal documents the survey requires, and the technician's safety confirmation for
    /// the current accepted assignment. No Manager readiness decision is involved.
    /// </summary>
    private async Task<StartConditionsView> StartConditionsAsync(InstallationProject p, InstallationAssignment? assignment, CancellationToken token)
    {
        var contract = await unitOfWork.GetContractAsync(p.ContractId, token);
        var survey = await unitOfWork.GetSurveyConclusionAsync(p.SurveyRequestId, token);
        var reviewed = contract?.IsV3 == true;
        var surveyValid = survey is not null && !survey.Blocks && (!reviewed || survey.MissingAssessment().Count == 0);
        var conditionsConfirmed = survey is not null && (!reviewed || survey.ConditionsConfirmed);
        var missingDocuments = BlockingChecklist(await unitOfWork.GetChecklistAsync(p.Id, false, token), survey);
        var safetyConfirmed = p.SafetyCheckStatus == SiteSafetyCheckStatuses.Confirmed && assignment is not null && p.SafetyCheckAssignmentId == assignment.Id
                              && p.SafetyCheckedByUserId == assignment.TechnicianUserId;
        string? blocked = null;
        if (contract is null || !contract.ReadyForInstallation) blocked = InstallationErrorCodes.ContractNotPaid;
        else if (!surveyValid) blocked = InstallationErrorCodes.SurveyNotValid;
        else if (!conditionsConfirmed) blocked = InstallationErrorCodes.SurveyConditionsNotConfirmed;
        else if (missingDocuments.Count > 0) blocked = InstallationErrorCodes.ChecklistIncomplete;
        else if (p.SafetyCheckStatus == SiteSafetyCheckStatuses.IssueReported && assignment is not null && p.SafetyCheckAssignmentId == assignment.Id)
            blocked = InstallationErrorCodes.SiteIssueReported;
        else if (!safetyConfirmed) blocked = InstallationErrorCodes.SiteSafetyNotConfirmed;
        return new StartConditionsView(contract?.ReadyForInstallation == true, surveyValid, conditionsConfirmed, missingDocuments,
            assignment is not null && p.SafetyCheckAssignmentId == assignment.Id ? p.SafetyCheckStatus : null, Local(p.SafetyCheckedAt), p.SafetyCheckedByUserId,
            p.SafetyCheckNote, blocked);
    }

    private static string StartBlockedMessage(string code) => code switch
    {
        InstallationErrorCodes.ContractNotPaid => "The contract must be signed by both parties and its 30% deposit verified before the installation starts.",
        InstallationErrorCodes.SurveyNotValid => "The site survey no longer supports the installation (not feasible, not suitable or incomplete): amend the survey first.",
        InstallationErrorCodes.SurveyConditionsNotConfirmed => "The survey's conditions are not confirmed as met for its current version.",
        InstallationErrorCodes.ChecklistIncomplete => "A legal document the survey requires is not recorded yet.",
        InstallationErrorCodes.SiteIssueReported => "A safety issue / difference with the survey was reported: re-assess the site and confirm it is safe before starting.",
        _ => "Confirm on site that the site is safe and matches the survey before starting.",
    };

    // ================================================================== Responsible technician

    public async Task<IReadOnlyList<InstallationTechnicianView>> ListForTechnicianAsync(Guid technicianUserId, CancellationToken cancellationToken)
    {
        var list = new List<InstallationTechnicianView>();
        foreach (var p in await unitOfWork.ListForTechnicianAsync(technicianUserId, cancellationToken))
            if (await VisibleAssignmentAsync(technicianUserId, p.Id, cancellationToken) is { } assignment)
                list.Add(await TechnicianViewAsync(p.Id, assignment, cancellationToken));
        return list;
    }

    /// <summary>Only a technician with a current (PENDING/ACCEPTED) or COMPLETED assignment on the project can read it (others: 404).</summary>
    public async Task<OperationResult<InstallationTechnicianView>> GetForTechnicianAsync(Guid technicianUserId, Guid projectId, CancellationToken cancellationToken)
        => await VisibleAssignmentAsync(technicianUserId, projectId, cancellationToken) is { } assignment
            ? OperationResult<InstallationTechnicianView>.Ok(await TechnicianViewAsync(projectId, assignment, cancellationToken))
            : NotFound<InstallationTechnicianView>();

    /// <summary>PENDING assignment → ACCEPTED; PENDING_TECHNICIAN_ACCEPTANCE → SCHEDULED (a started project keeps its status). Repeating it is a no-op.</summary>
    public Task<OperationResult<InstallationTechnicianView>> AcceptAssignmentAsync(Guid technicianUserId, Guid projectId, int? expectedRevision, CancellationToken cancellationToken)
        => TechnicianActionAsync(technicianUserId, projectId, expectedRevision, requireAccepted: false, async (p, assignment, now, _) =>
        {
            if (assignment.Status == AssignmentStatuses.Accepted) return OperationResult<bool>.Fail(Noop, "already accepted");
            if (now >= assignment.EndsAt)
                return Fail(InstallationErrorCodes.InvalidState, "The assigned interval has passed. Ask the manager to reschedule.");
            var from = p.Status;
            assignment.Status = AssignmentStatuses.Accepted;
            assignment.RespondedAt = now;
            p.TechnicianAcceptedAt = now;
            if (p.Status == InstallationStatuses.PendingTechnicianAcceptance) p.Status = InstallationStatuses.Scheduled;
            Event(projectId, InstallationEventTypes.AssignmentAccepted, technicianUserId, from, p.Status, null, now);
            if (from == InstallationStatuses.PendingTechnicianAcceptance)
                unitOfWork.AddNotification(p.CustomerUserId, CustomerNotificationTypes.InstallationScheduled,
                    $"Your installation is scheduled for {When(p.ScheduledStartsAt, now)}; the technician has confirmed.", now);
            return await Task.FromResult(OperationResult<bool>.Ok(true));
        }, cancellationToken);

    /// <summary>
    /// PENDING assignment → DECLINED (reason required, visible to the Manager); PENDING_TECHNICIAN_ACCEPTANCE → PENDING_ASSIGNMENT.
    /// An accepted job cannot be declined (the Manager reassigns it).
    /// </summary>
    public async Task<OperationResult<InstallationTechnicianView>> DeclineAssignmentAsync(Guid technicianUserId, Guid projectId, string? reason, int? expectedRevision,
        CancellationToken cancellationToken)
    {
        var why = Trim(reason, 500);
        if (why is null) return OperationResult<InstallationTechnicianView>.Fail(InstallationErrorCodes.ReasonRequired, "Tell the manager why you decline.");
        Guid? declined = null;
        var result = await MutateTechnicianAsync(technicianUserId, projectId, expectedRevision, requireAccepted: false, (p, assignment, now, _) =>
        {
            if (assignment.Status != AssignmentStatuses.Pending)
                return Task.FromResult(Fail(InstallationErrorCodes.AssignmentNotPending, "Only an assignment waiting for your answer can be declined."));
            var from = p.Status;
            assignment.Status = AssignmentStatuses.Declined;
            assignment.RespondedAt = now;
            assignment.ResponseReason = why;
            assignment.ClosedAt = now;
            declined = assignment.Id;
            p.ResponsibleTechnicianUserId = null;
            p.TechnicianAcceptedAt = null;
            if (p.Status == InstallationStatuses.PendingTechnicianAcceptance) p.Status = InstallationStatuses.PendingAssignment;
            Event(projectId, InstallationEventTypes.AssignmentDeclined, technicianUserId, from, p.Status, why, now);
            return Task.FromResult(OperationResult<bool>.Ok(true));
        }, cancellationToken);
        // The technician who agreed the date can no longer do it: the schedule must be chosen again (the project waits for a Manager or a new date).
        if (result.Succeeded)
            await unitOfWork.ExecuteInTransactionAsync<bool>(async token =>
            {
                var project = await unitOfWork.FindProjectAsync(projectId, false, token);
                if (project is null) return (false, false);
                await InstallationScheduleHandlers.ReleaseLiveAsync(unitOfWork, project.ContractId, technicianUserId, $"Technician declined the assignment: {why}", true,
                    time.GetUtcNow(), token);
                await unitOfWork.SaveChangesAsync(token);
                return (true, true);
            }, cancellationToken);
        if (!result.Succeeded) return result.As<InstallationTechnicianView>();
        var assignment = (await unitOfWork.GetAssignmentsAsync(projectId, false, cancellationToken)).Single(a => a.Id == declined);
        return OperationResult<InstallationTechnicianView>.Ok(await TechnicianViewAsync(projectId, assignment, cancellationToken));
    }

    /// <summary>
    /// SCHEDULED → IN_PROGRESS by the responsible technician of the current ACCEPTED assignment, when every start condition holds (no Manager readiness
    /// approval since 2026-12-12): contract signed by both parties with its deposit verified, the survey still valid with its conditions confirmed, the legal
    /// documents the survey requires recorded, and the technician's on-site safety confirmation for this assignment. <paramref name="confirmation"/> records
    /// that confirmation in the same transaction (an unsafe site is reported with <see cref="RecordSafetyCheckAsync"/> instead). The scheduled dates are kept
    /// for planning only (business decision 2026-11-17). Idempotent: an IN_PROGRESS project is returned unchanged.
    /// </summary>
    public Task<OperationResult<InstallationTechnicianView>> StartProjectAsync(Guid technicianUserId, Guid projectId, CancellationToken cancellationToken,
        SiteSafetyCheckInput? confirmation = null)
        => (confirmation is { } c && !(c.SiteSafe && c.MatchesSurvey))
            ? Task.FromResult(OperationResult<InstallationTechnicianView>.Fail(CommonErrorCodes.ValidationFailed,
                "The start confirms a safe site matching the survey; report an unsafe site or a difference with POST …/safety-check instead."))
            : TechnicianActionAsync(technicianUserId, projectId, null, requireAccepted: true, async (p, assignment, now, token) =>
        {
            if (p.Status == InstallationStatuses.InProgress) return OperationResult<bool>.Fail(Noop, "already started");
            if (p.Status != InstallationStatuses.Scheduled) return Fail(InstallationErrorCodes.InvalidState, "Only scheduled projects can start.");
            if (confirmation is not null)
            {
                var note = Trim(confirmation.Note, 1000);
                if (p.SafetyCheckStatus == SiteSafetyCheckStatuses.IssueReported && p.SafetyCheckAssignmentId == assignment.Id && note is null)
                    return OperationResult<bool>.Fail(CommonErrorCodes.ValidationFailed, "An issue was reported: describe the re-assessment that makes the site safe now.",
                        new Dictionary<string, string[]> { ["note"] = ["Required to lift a reported issue."] });
                ApplySafetyCheck(p, assignment, true, note, technicianUserId, now);
                Event(projectId, InstallationEventTypes.SiteSafetyConfirmed, technicianUserId, null, null, note ?? "site safe and matching the survey (at the start)", now);
            }
            var conditions = await StartConditionsAsync(p, assignment, token);
            if (conditions.BlockedReason is { } blocked)
                return OperationResult<bool>.Fail(blocked, StartBlockedMessage(blocked),
                    new { missingDocuments = conditions.MissingDocuments, conditions.SafetyCheckStatus });
            p.Status = InstallationStatuses.InProgress;
            p.StartedAt = now;
            Event(projectId, InstallationEventTypes.ProjectStarted, technicianUserId, InstallationStatuses.Scheduled, p.Status, null, now);
            unitOfWork.AddNotification(p.CustomerUserId, CustomerNotificationTypes.InstallationStarted, "The installation work at your site has started.", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);

    /// <summary>Links a verified INSTALLATION_EVIDENCE photo uploaded by the responsible technician to the current round (each file once).</summary>
    public async Task<OperationResult<InstallationTechnicianView>> AddEvidenceAsync(Guid technicianUserId, Guid projectId, Guid fileId, string? caption, CancellationToken cancellationToken)
    {
        if (await VisibleAssignmentAsync(technicianUserId, projectId, cancellationToken) is not { } visible || !AssignmentStatuses.IsCurrent(visible.Status))
            return NotFound<InstallationTechnicianView>();
        var verified = await files.RequireVerifiedAsync([fileId], FilePurposes.InstallationEvidence, technicianUserId, cancellationToken);
        if (!verified.Succeeded) return verified.As<InstallationTechnicianView>();
        return await TechnicianActionAsync(technicianUserId, projectId, null, requireAccepted: true, async (p, _, now, token) =>
        {
            if (!InstallationStatuses.IsStarted(p.Status)) return Fail(InstallationErrorCodes.InvalidState, "Evidence is added while the installation is in progress or in rework.");
            if (await unitOfWork.IsEvidenceFileUsedAsync(fileId, token)) return Fail(FileErrorCodes.AlreadyLinked, "This photo is already used as evidence.");
            unitOfWork.Add(new InstallationEvidence
            {
                Id = Guid.NewGuid(), ProjectId = projectId, Round = p.CurrentRound, FileId = fileId, Caption = Trim(caption, 300),
                AddedByUserId = technicianUserId, AddedAt = now,
            });
            Event(projectId, InstallationEventTypes.EvidenceAdded, technicianUserId, null, null, $"round {p.CurrentRound}", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>
    /// Registers what was installed: serialised devices (one row each, serial unique per manufacturer) and lots confirmed by count (one row per
    /// catalog product and quantity, no serial number is invented), in one transaction. Every entry is checked against the catalog; the installed
    /// counts are compared with the contract by <see cref="EquipmentComparisonAsync"/>, so a 100-panel contract is confirmed with a single
    /// "PANEL × 100" lot and any difference still needs the Manager's and the customer's approval. Audited as ASSETS_REGISTERED with the counts.
    /// </summary>
    /// <param name="idempotencyKey">Optional client key (header <c>Idempotency-Key</c>): the same key with an equivalent request replays (no new asset, the current
    /// technician view is returned); with a different request it is 409 INSTALLATION_IDEMPOTENCY_KEY_REUSED. Without a key the behaviour is unchanged.</param>
    /// <remarks>Every registration (single, list, range, lot) is refused beyond the authorized quantity per equipment type (<see cref="AuthorizedQuantityProblemAsync"/>),
    /// checked inside the transaction: the project revision serialises concurrent registrations.</remarks>
    public async Task<OperationResult<InstallationTechnicianView>> RegisterAssetsAsync(Guid technicianUserId, Guid projectId, IReadOnlyList<AssetInput> assets, CancellationToken cancellationToken,
        string? idempotencyKey = null)
    {
        if (idempotencyKey is not null && !IdempotencyKeyValid(idempotencyKey))
            return OperationResult<InstallationTechnicianView>.Fail(InstallationErrorCodes.IdempotencyKeyInvalid, "The Idempotency-Key header is invalid.",
                new Dictionary<string, string[]> { ["Idempotency-Key"] = [$"Use {InstallationLimits.MinIdempotencyKeyLength}–{InstallationLimits.MaxIdempotencyKeyLength} characters of A–Z, a–z, 0–9, '.', '_', ':' or '-' (a UUID is recommended)."] });
        if (assets.Count is < 1 or > InstallationLimits.MaxAssetsPerRequest)
            return OperationResult<InstallationTechnicianView>.Fail(CommonErrorCodes.ValidationFailed, $"Register between 1 and {InstallationLimits.MaxAssetsPerRequest} entries at a time.");
        if (assets.Any(a => !AssetShapeValid(a)))
            return OperationResult<InstallationTechnicianView>.Fail(CommonErrorCodes.ValidationFailed, AssetShapeMessage);
        var quantityErrors = new Dictionary<string, string[]>();
        for (var i = 0; i < assets.Count; i++) AddQuantityErrors(assets[i], $"assets[{i}].", quantityErrors);
        if (quantityErrors.Count > 0)
            return OperationResult<InstallationTechnicianView>.Fail(InstallationErrorCodes.AssetQuantityInvalid, "One or more entries mix serial numbers and quantities incorrectly.", quantityErrors);
        var keys = assets.Where(a => !a.IsLot).Select(a => (a.Manufacturer.Trim().ToUpperInvariant(), a.SerialNumber!.Trim().ToUpperInvariant())).ToList();
        if (keys.Distinct().Count() != keys.Count)
            return OperationResult<InstallationTechnicianView>.Fail(InstallationErrorCodes.DuplicateSerial, "The same serial number appears twice in the request.");

        // A referenced catalog product must exist and be of the asset's kind. Panels and inverters (the contracted equipment) always reference
        // their catalog product. The equipment warranty comes from the catalog, never from the technician: a duration that differs is refused.
        var products = await unitOfWork.GetAssetProductsAsync(assets.Where(a => a.ProductId is not null).Select(a => a.ProductId!.Value).Distinct().ToList(), cancellationToken);
        var productErrors = new Dictionary<string, string[]>();
        for (var i = 0; i < assets.Count; i++) AddProductErrors(assets[i], products, $"assets[{i}].", productErrors);
        if (productErrors.Count > 0)
            return OperationResult<InstallationTechnicianView>.Fail(InstallationErrorCodes.AssetProductInvalid, "One or more assets do not match the catalog.", productErrors);

        var hash = idempotencyKey is null ? null : RegistrationHash(assets);
        var result = await MutateTechnicianAsync(technicianUserId, projectId, null, requireAccepted: true, async (p, _, now, token) =>
        {
            // A key already committed by this technician on this project: the same request is a replay (nothing written), another one a conflict.
            if (idempotencyKey is not null
                && await unitOfWork.FindRequestKeyAsync(technicianUserId, projectId, InstallationRequestOperations.RegisterAssets, idempotencyKey, token) is { } used)
                return used.RequestHash == hash ? OperationResult<bool>.Fail(Noop, "replay") : KeyReused();
            if (!InstallationStatuses.IsStarted(p.Status))
                return Fail(InstallationErrorCodes.InvalidState, "Assets are registered while the installation is in progress or in rework.");
            // One query per manufacturer (a 500-serial batch does not issue 500 lookups); the first clash in request order is reported.
            var registered = await unitOfWork.FindRegisteredSerialsAsync(keys, token);
            if (keys.FirstOrDefault(registered.Contains) is { Item1: not null } clash)
                return OperationResult<bool>.Fail(InstallationErrorCodes.DuplicateSerial, $"Serial {clash.Item2} from {clash.Item1} is already registered.");
            if (await AuthorizedQuantityProblemAsync(p, assets, token) is { } exceeded) return exceeded;
            // Business V3: each device is linked to its contract warranty line (same catalog product) and takes the contractual duration; a contract
            // without a schedule (legacy) keeps the catalog behaviour and no link.
            var schedule = warranty is null ? [] : (await warranty.ListContractItemsAsync(p.ContractId, token))
                .Where(i => i.Category == Warranty.WarrantyCategories.Manufacturer && i.ProductId is not null).OrderBy(i => i.LineNumber).ToList();
            foreach (var a in assets)
            {
                var line = a.ProductId is { } lineProduct ? schedule.FirstOrDefault(i => i.ProductId == lineProduct) : null;
                var contractual = line is { Status: Warranty.ContractWarrantyItemStatuses.Snapshotted, DurationMonths: { } contractMonths } ? contractMonths : (int?)null;
                unitOfWork.Add(new InstalledAsset
                {
                    Id = Guid.NewGuid(), ProjectId = projectId, AssetType = a.AssetType.Trim().ToUpperInvariant(), ProductId = a.ProductId,
                    Manufacturer = a.Manufacturer.Trim().ToUpperInvariant(), Model = a.Model.Trim(), SerialNumber = a.IsLot ? null : a.SerialNumber!.Trim().ToUpperInvariant(),
                    Quantity = a.Units, PositionCode = Trim(a.PositionCode, 50), RegisteredByUserId = technicianUserId, RegisteredAt = now,
                    WarrantyMonths = a.ProductId is { } id && products.TryGetValue(id, out var catalog) ? catalog.WarrantyMonths : null,
                    // The source of the duration; its start (and so its end) stays unset until the start rule is decided.
                    WarrantySource = a.ProductId is { } pid && products.TryGetValue(pid, out var source) && source.WarrantyMonths is not null
                        ? EquipmentWarrantySources.CatalogProduct : null,
                    ContractWarrantyItemId = line?.Id,
                } is var asset && contractual is { } agreed ? WithContractualWarranty(asset, agreed) : asset);
            }
            if (assets.Any(a => a.AssetType.Trim().ToUpperInvariant() is AssetTypes.Panel or AssetTypes.Inverter))
                await SupersedeActiveSubstitutionAsync(projectId, now, token);
            Event(projectId, InstallationEventTypes.AssetsRegistered, technicianUserId, null, null,
                idempotencyKey is null ? RegistrationSummary(assets) : $"{RegistrationSummary(assets)}; key {idempotencyKey}", now);
            // Committed with the assets: the key exists exactly when this registration does (a rollback leaves the key free for a retry).
            if (idempotencyKey is not null)
                unitOfWork.Add(new InstallationRequestKey
                {
                    Id = Guid.NewGuid(), ProjectId = projectId, ActorUserId = technicianUserId, Operation = InstallationRequestOperations.RegisterAssets,
                    Key = idempotencyKey, RequestHash = hash!, ResultRevision = p.Revision, CreatedAt = now,
                });
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        if (result.ErrorCode == RequestKeyRace)
        {
            // Two requests with the same key raced past the lookup; the unique index let one commit. Decide against what committed.
            var used = await unitOfWork.FindRequestKeyAsync(technicianUserId, projectId, InstallationRequestOperations.RegisterAssets, idempotencyKey!, cancellationToken);
            result = used is not null && used.RequestHash == hash ? OperationResult<bool>.Ok(true) : KeyReused();
        }
        return result.Succeeded ? await GetForTechnicianAsync(technicianUserId, projectId, cancellationToken) : result.As<InstallationTechnicianView>();
    }

    private static OperationResult<bool> KeyReused()
        => Fail(InstallationErrorCodes.IdempotencyKeyReused, "This Idempotency-Key was already used for a different registration on this project. Use a new key for a new request.");

    internal static bool IdempotencyKeyValid(string key)
        => key.Length is >= InstallationLimits.MinIdempotencyKeyLength and <= InstallationLimits.MaxIdempotencyKeyLength
           && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-');

    /// <summary>SHA-256 of the normalised entries in request order (what is stored, not how it was typed): equivalent requests hash alike.</summary>
    internal static string RegistrationHash(IReadOnlyList<AssetInput> assets)
    {
        var canonical = new System.Text.StringBuilder();
        foreach (var a in assets)
            canonical.Append(a.AssetType.Trim().ToUpperInvariant()).Append('|').Append(a.ProductId?.ToString() ?? "").Append('|')
                .Append(a.Manufacturer.Trim().ToUpperInvariant()).Append('|').Append(a.Model.Trim()).Append('|')
                .Append(a.IsLot ? "" : a.SerialNumber!.Trim().ToUpperInvariant()).Append('|').Append(a.Units).Append('|')
                .Append(Trim(a.PositionCode, 50) ?? "").Append('|').Append(a.WarrantyMonths?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "").Append('\n');
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical.ToString()))).ToLowerInvariant();
    }

    /// <summary>Audit detail of a registration: units per type, telling serialised devices from lots, e.g. "101 units in 2 entries: PANEL ×100 (100 by count), INVERTER ×1 (1 serial)".</summary>
    internal static string RegistrationSummary(IReadOnlyList<AssetInput> assets)
    {
        var groups = assets.GroupBy(a => a.AssetType.Trim().ToUpperInvariant()).Select(g =>
        {
            var serials = g.Count(a => !a.IsLot);
            var byCount = g.Where(a => a.IsLot).Sum(a => a.Units);
            var parts = new List<string>();
            if (serials > 0) parts.Add($"{serials} serial{(serials == 1 ? "" : "s")}");
            if (byCount > 0) parts.Add($"{byCount} by count");
            return $"{g.Key} ×{g.Sum(a => a.Units)} ({string.Join(", ", parts)})";
        });
        return $"{assets.Sum(a => a.Units)} units in {assets.Count} entr{(assets.Count == 1 ? "y" : "ies")}: {string.Join(", ", groups)}";
    }

    internal static readonly string AssetShapeMessage =
        $"Each entry needs a type ({string.Join(", ", AssetTypes.All)}), manufacturer and model (≤100), a serial number (≤100) or a quantity, and a warranty of 0–600 months.";

    /// <summary>
    /// Type, manufacturer, model, serial and warranty bounds shared by registration and correction (400 VALIDATION_FAILED otherwise). The position
    /// code is not refused when long: both operations keep its first 50 characters, as registration always did.
    /// </summary>
    internal static bool AssetShapeValid(AssetInput a)
        => AssetTypes.All.Contains(a.AssetType?.Trim().ToUpperInvariant() ?? "") && !string.IsNullOrWhiteSpace(a.Manufacturer) && a.Manufacturer.Trim().Length <= 100
           && !string.IsNullOrWhiteSpace(a.Model) && a.Model.Trim().Length <= 100
           && !(a.SerialNumber is { } serial && serial.Trim().Length > 100) && a.WarrantyMonths is null or (>= 0 and <= 600);

    /// <summary>Serial-versus-quantity rules shared by registration and correction (field keys prefixed with <paramref name="prefix"/>).</summary>
    internal static void AddQuantityErrors(AssetInput a, string prefix, Dictionary<string, string[]> errors)
    {
        if (a.IsLot)
        {
            if (a.Quantity is not (>= 1 and <= InstallationLimits.MaxLotQuantity))
                errors[$"{prefix}quantity"] = [$"Without a serial number give the installed quantity (1–{InstallationLimits.MaxLotQuantity})."];
            if (a.ProductId is null)
                errors[$"{prefix}productId"] = ["A quantity confirmation names its catalog product; a device without a catalog product is registered with its serial number."];
        }
        else if (a.Quantity is { } quantity && quantity != 1)
            errors[$"{prefix}quantity"] = ["A serialised device is one unit: leave quantity empty, or register a lot without serial numbers."];
    }

    /// <summary>Catalog rules shared by registration and correction: product exists (not deleted), matches the asset type, warranty only from the catalog.</summary>
    internal static void AddProductErrors(AssetInput a, IReadOnlyDictionary<Guid, AssetCatalogProduct> products, string prefix, Dictionary<string, string[]> errors)
    {
        var type = a.AssetType.Trim().ToUpperInvariant();
        if (a.ProductId is not { } productId)
        {
            if (type is AssetTypes.Panel or AssetTypes.Inverter) errors[$"{prefix}productId"] = [$"A {type} must reference its catalog product."];
            else if (a.WarrantyMonths is not null)
                errors[$"{prefix}warrantyMonths"] = ["Without a catalog product there is no verified warranty; leave warrantyMonths empty."];
            return;
        }
        var problem = !products.TryGetValue(productId, out var product) ? "is not a catalog product"
            : !AssetMatchesProduct(type, product.ProductType) ? $"is a {product.ProductType}, not a {type}"
            : null;
        if (problem is not null) errors[$"{prefix}productId"] = [$"Product {productId} {problem}."];
        else if (a.WarrantyMonths is { } months && months != product!.WarrantyMonths)
            errors[$"{prefix}warrantyMonths"] = [$"The warranty comes from the catalog product ({product.WarrantyMonths?.ToString() ?? "none"} months); leave it empty."];
    }

    /// <summary>PANEL / INVERTER assets must reference a product of that catalog type; other assets must not reference a priced service.</summary>
    private static bool AssetMatchesProduct(string assetType, string productType)
    {
        var type = Catalog.Constants.ProductTypes.Normalize(productType);
        return assetType switch
        {
            AssetTypes.Panel => type == Catalog.Constants.ProductTypes.SolarPanel,
            AssetTypes.Inverter => type == Catalog.Constants.ProductTypes.Inverter,
            _ => !Catalog.Constants.ProductTypes.IsService(type),
        };
    }

    /// <summary>
    /// IN_PROGRESS/REWORK_REQUIRED → PENDING_CUSTOMER_ACCEPTANCE: at least one evidence photo of the current round and (configurable)
    /// a registered PANEL and INVERTER. Opens acceptance round <c>AcceptanceRound + 1</c>.
    /// </summary>
    public async Task<OperationResult<InstallationTechnicianView>> ReportCompletionAsync(Guid technicianUserId, Guid projectId, string? completionReport, int? expectedRevision,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(completionReport) || completionReport.Trim().Length > 8000)
            return OperationResult<InstallationTechnicianView>.Fail(CommonErrorCodes.ValidationFailed, "A completion report (≤ 8000 characters) is required.");
        return await TechnicianActionAsync(technicianUserId, projectId, expectedRevision, requireAccepted: true, async (p, assignment, now, token) =>
        {
            if (!InstallationStatuses.IsStarted(p.Status))
                return Fail(InstallationErrorCodes.InvalidState, "Completion is reported for a project in progress or in rework.");
            var round = p.CurrentRound;
            if (!(await unitOfWork.GetEvidenceAsync(projectId, token)).Any(e => e.Round == round))
                return Fail(InstallationErrorCodes.EvidenceRequired, $"Add at least one verified photo for round {round} before reporting completion.");
            var assets = await unitOfWork.GetAssetsAsync(projectId, token);
            var missing = new[] { AssetTypes.Panel, AssetTypes.Inverter }.Where(type => !assets.Any(a => a.AssetType == type)).ToList();
            if (options.RequirePanelAndInverterAssets && missing.Count > 0)
                return OperationResult<bool>.Fail(InstallationErrorCodes.AssetsRequired, "Register the installed panels and inverter before reporting completion.", new { missing });
            if ((await unitOfWork.GetAcceptancesAsync(projectId, false, token)).Any(a => a.Decision == AcceptanceDecisions.Pending))
                return Fail(InstallationErrorCodes.InvalidState, "A completion report is already waiting for its acceptance.");
            if (await EquipmentComparisonAsync(p, token) is { Status: EquipmentComparisonStatuses.ApprovalRequired } comparison)
                return OperationResult<bool>.Fail(InstallationErrorCodes.SubstitutionApprovalRequired,
                    "The installed panels / inverters differ from the contract. A Manager must approve the substitution first.", new { differences = comparison.Differences });
            // Re-checked at completion (corrections of lots could otherwise raise the count after registration).
            if (await AuthorizedQuantityProblemAsync(p, [], token) is { } exceeded) return exceeded;
            // Owner rule 2026-12-08: a count-only lot is temporary; every installed panel and inverter is completed with its own actual serial
            // (installations completed before the rule keep their lots and identify devices later, when needed).
            var unidentified = assets.Where(a => a.ServiceRequestId is null && a.SerialNumber is null && a.AssetType is AssetTypes.Panel or AssetTypes.Inverter)
                .Select(a => new { assetId = a.Id, a.AssetType, a.Quantity }).ToList();
            if (unidentified.Count > 0)
                return OperationResult<bool>.Fail(InstallationErrorCodes.SerialsRequired,
                    "Register the actual serial of every installed panel and inverter (individually, as a list or as a range) and remove the count-only entries "
                    + "before reporting completion.", new { unidentified });

            var from = p.Status;
            p.AcceptanceRound = round;
            unitOfWork.Add(new InstallationAcceptance
            {
                Id = Guid.NewGuid(), ProjectId = projectId, Round = round, RequestedByUserId = technicianUserId, RequestedAt = now,
                CompletionReport = completionReport.Trim(), Decision = AcceptanceDecisions.Pending,
            });
            p.Status = InstallationStatuses.PendingCustomerAcceptance;
            p.AcceptanceRequestedAt = now;
            // The technician's execution is finished: the unused rest of the reserved interval is released for scheduling (EffectiveBusy). The
            // assignment stays ACCEPTED and the project waits for the customer: nothing about acceptance, handover or the 70 % balance changes here.
            assignment.WorkReportedAt = now;
            Event(projectId, InstallationEventTypes.CompletionReported, technicianUserId, from, p.Status,
                now < assignment.EndsAt ? $"round {round}; technician time released from {now:O} (reserved until {assignment.EndsAt:O})" : $"round {round}", now);
            // 2026-11-19: the customer accepts or requests rework in the app (the technician never accepts for the customer).
            unitOfWork.AddNotification(p.CustomerUserId, CustomerNotificationTypes.InstallationAcceptanceRequested,
                $"Đội thi công đã báo cáo hoàn thành (lượt {round}). Vui lòng kiểm tra và nghiệm thu, hoặc yêu cầu sửa chữa kèm lý do, trong ứng dụng.", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    // ================================================================== Customer

    public async Task<IReadOnlyList<InstallationCustomerView>> ListForCustomerAsync(Guid customerUserId, CancellationToken cancellationToken)
    {
        var list = new List<InstallationCustomerView>();
        foreach (var p in await unitOfWork.ListForCustomerAsync(customerUserId, cancellationToken)) list.Add(await CustomerViewAsync(p.Id, cancellationToken));
        return list;
    }

    public async Task<OperationResult<InstallationCustomerView>> GetForCustomerAsync(Guid customerUserId, Guid projectId, CancellationToken cancellationToken)
    {
        var project = await unitOfWork.FindProjectAsync(projectId, false, cancellationToken);
        return project is null || project.CustomerUserId != customerUserId
            ? NotFound<InstallationCustomerView>()
            : OperationResult<InstallationCustomerView>.Ok(await CustomerViewAsync(projectId, cancellationToken));
    }

    /// <summary>Handover of a COMPLETED project (customer owner or staff): assets with warranty end dates, evidence and acceptance history.</summary>
    public async Task<OperationResult<HandoverView>> GetHandoverAsync(Guid userId, bool isStaff, Guid projectId, CancellationToken cancellationToken)
    {
        var project = await unitOfWork.FindProjectAsync(projectId, false, cancellationToken);
        if (project is null || (!isStaff && project.CustomerUserId != userId)) return NotFound<HandoverView>();
        if (project.Status != InstallationStatuses.Completed || project.HandoverAt is not { } handover)
            return OperationResult<HandoverView>.Fail(InstallationErrorCodes.NotHandedOver, "The installation has not been handed over yet.");
        var start = calendar.LocalDateOf(handover);
        var assets = (await unitOfWork.GetAssetsAsync(projectId, cancellationToken))
            .Select(a => new HandoverAssetView(a.AssetType, a.ProductId, a.Manufacturer, a.Model, a.SerialNumber, a.PositionCode, a.WarrantyMonths,
                a.WarrantyMonths is { } months ? start.AddMonths(months) : null, a.Quantity)).ToList();
        var technician = (await unitOfWork.GetAssignmentsAsync(projectId, false, cancellationToken)).Where(a => a.Status == AssignmentStatuses.Completed)
            .Select(a => (Guid?)a.TechnicianUserId).FirstOrDefault();
        var names = technician is { } t ? await unitOfWork.GetUserNamesAsync([t], cancellationToken) : new Dictionary<Guid, string>();
        return OperationResult<HandoverView>.Ok(new HandoverView(projectId, project.ContractId, Local(handover)!.Value,
            technician is { } id ? names.GetValueOrDefault(id) : null, assets,
            await EvidenceAsync(projectId, cancellationToken), await AcceptancesAsync(projectId, cancellationToken)));
    }

    // ================================================================== internals

    /// <param name="allowNoZone">Candidates and assignment accept a commune without an active zone (every technician is then cross-zone).</param>
    private async Task<OperationResult<SiteCoverage>> CoverageAsync(InstallationProject project, CancellationToken cancellationToken, bool allowNoZone = false)
    {
        var coverage = await scheduling.GetSiteCoverageAsync(project.PropertySiteId, cancellationToken);
        return CoverageFailure<SiteCoverage>(coverage, allowNoZone) ?? OperationResult<SiteCoverage>.Ok(coverage);
    }

    /// <summary>True when the technician has an active membership in the site's (active) zone.</summary>
    private async Task<bool> MemberOfAsync(Guid technicianUserId, SiteCoverage coverage, CancellationToken cancellationToken)
        => coverage.Zone is { } zone && (await scheduling.ListTechnicianZonesAsync(technicianUserId, cancellationToken)).Any(z => z.Id == zone.Id);

    /// <summary>Same codes and messages as survey booking: SITE_LOCATION_REQUIRED, NO_ZONE_COVERAGE, ZONE_NOT_SERVICEABLE (422); null when covered.</summary>
    private static OperationResult<T>? CoverageFailure<T>(SiteCoverage coverage, bool allowNoZone = false) => coverage.Status switch
    {
        CoverageStatuses.SiteLocationRequired => OperationResult<T>.Fail(InstallationErrorCodes.SiteLocationRequired, CoverageMessages.SiteLocationRequired),
        CoverageStatuses.NoZoneCoverage when allowNoZone => null,
        CoverageStatuses.NoZoneCoverage => OperationResult<T>.Fail(InstallationErrorCodes.NoZoneCoverage, CoverageMessages.NoZoneCoverage),
        CoverageStatuses.ZoneNotServiceable => OperationResult<T>.Fail(InstallationErrorCodes.ZoneNotServiceable, CoverageMessages.ZoneNotServiceable),
        _ => null,
    };

    /// <summary>The technician's assignment that lets them see the project: current (PENDING/ACCEPTED), else the COMPLETED one.</summary>
    private async Task<InstallationAssignment?> VisibleAssignmentAsync(Guid technicianUserId, Guid projectId, CancellationToken cancellationToken)
        => VisibleAssignmentOf(await unitOfWork.GetAssignmentsAsync(projectId, false, cancellationToken), technicianUserId);

    /// <summary>Shared with <see cref="InstallationEvidenceHandlers"/>: the same visibility rule for every technician read.</summary>
    internal static InstallationAssignment? VisibleAssignmentOf(IEnumerable<InstallationAssignment> assignments, Guid technicianUserId)
    {
        var mine = assignments.Where(a => a.TechnicianUserId == technicianUserId).ToList();
        return mine.FirstOrDefault(a => AssignmentStatuses.IsCurrent(a.Status)) ?? mine.Where(a => a.Status == AssignmentStatuses.Completed).MaxBy(a => a.AssignedAt);
    }

    /// <summary>A responsible-technician change; returns the technician view of the (still current) assignment.</summary>
    private async Task<OperationResult<InstallationTechnicianView>> TechnicianActionAsync(Guid technicianUserId, Guid projectId, int? expectedRevision, bool requireAccepted,
        Func<InstallationProject, InstallationAssignment, DateTimeOffset, CancellationToken, Task<OperationResult<bool>>> change, CancellationToken cancellationToken)
    {
        var result = await MutateTechnicianAsync(technicianUserId, projectId, expectedRevision, requireAccepted, change, cancellationToken);
        if (!result.Succeeded) return result.As<InstallationTechnicianView>();
        return await GetForTechnicianAsync(technicianUserId, projectId, cancellationToken);
    }

    /// <summary>
    /// The caller must be the technician of the project's current assignment (re-read inside the transaction, so a concurrent
    /// reassignment wins cleanly); otherwise 404 without revealing the project. Execution actions also need it ACCEPTED.
    /// </summary>
    private async Task<OperationResult<bool>> MutateTechnicianAsync(Guid technicianUserId, Guid projectId, int? expectedRevision, bool requireAccepted,
        Func<InstallationProject, InstallationAssignment, DateTimeOffset, CancellationToken, Task<OperationResult<bool>>> change, CancellationToken cancellationToken)
    {
        if (await VisibleAssignmentAsync(technicianUserId, projectId, cancellationToken) is not { } visible || !AssignmentStatuses.IsCurrent(visible.Status))
            return Fail(InstallationErrorCodes.ProjectNotFound, "Project was not found.");
        return await MutateAsync(projectId, expectedRevision, [technicianUserId], async (p, now, token) =>
        {
            var current = await unitOfWork.GetCurrentAssignmentAsync(projectId, true, token);
            if (current is null || current.TechnicianUserId != technicianUserId) return Fail(InstallationErrorCodes.ProjectNotFound, "Project was not found.");
            if (requireAccepted && current.Status != AssignmentStatuses.Accepted)
                return Fail(InstallationErrorCodes.AssignmentNotAccepted, "Accept the assignment first.");
            // Rework after a reported completion: that assignment's time was released, so on-site work needs a new assignment first.
            if (requireAccepted && p.Status == InstallationStatuses.ReworkRequired && current.WorkReportedAt is not null)
                return Fail(InstallationErrorCodes.ReworkScheduleRequired,
                    "Rework needs a new installation schedule: a Manager/Admin assigns the rework interval and the technician accepts it before work resumes.");
            return await change(p, current, now, token);
        }, cancellationToken);
    }

    /// <summary>
    /// One transaction: optional technician locks, re-read the project, check the expected revision, bump the revision, apply the
    /// change, save, commit. A <see cref="Noop"/> outcome rolls back and reports success. Database conflicts map to stable codes.
    /// </summary>
    private async Task<OperationResult<bool>> MutateAsync(Guid projectId, int? expectedRevision, IEnumerable<Guid>? lockTechnicians,
        Func<InstallationProject, DateTimeOffset, CancellationToken, Task<OperationResult<bool>>> change, CancellationToken cancellationToken)
    {
        try
        {
            var outcome = await unitOfWork.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                if (lockTechnicians is not null) await unitOfWork.LockTechniciansAsync(lockTechnicians, token);
                var project = await unitOfWork.FindProjectAsync(projectId, true, token);
                if (project is null) return (Fail(InstallationErrorCodes.ProjectNotFound, "Project was not found."), false);
                if (expectedRevision is { } expected && project.Revision != expected)
                    return (OperationResult<bool>.Fail(InstallationErrorCodes.StaleRevision, "The project changed meanwhile. Reload and try again.",
                        new { currentRevision = project.Revision }), false);
                var now = time.GetUtcNow();
                // The revision guard is part of the first UPDATE of the project row (concurrency token).
                project.UpdatedAt = now;
                project.Revision++;
                var result = await change(project, now, token);
                if (!result.Succeeded) return (result, false);
                await unitOfWork.SaveChangesAsync(token);
                return (result, true);
            }, cancellationToken);
            return outcome.ErrorCode == Noop ? OperationResult<bool>.Ok(true) : outcome;
        }
        catch (SchedulingConflictException ex)
        {
            // Survey holds re-homed inside an assignment are saved through the scheduling unit of work.
            return ex.Kind == SchedulingConflictException.TechnicianOverlap
                ? Fail(EligibilityReasons.ScheduleConflict, IneligibleMessage(EligibilityReasons.ScheduleConflict))
                : Fail(InstallationErrorCodes.StaleRevision, "The project changed meanwhile. Reload and try again.");
        }
        catch (PersistenceConflictException ex)
        {
            if (ex.Kind == PersistenceConflictException.ExclusionViolation)
                return Fail(EligibilityReasons.ScheduleConflict, IneligibleMessage(EligibilityReasons.ScheduleConflict));
            if (ex.Kind == PersistenceConflictException.UniqueViolation && ex.Constraint?.Contains("serial", StringComparison.OrdinalIgnoreCase) == true)
                return Fail(InstallationErrorCodes.DuplicateSerial, "A serial number is already registered.");
            if (ex.Kind == PersistenceConflictException.UniqueViolation && ex.Constraint?.Contains("material_usage", StringComparison.OrdinalIgnoreCase) == true)
                return Fail(InstallationErrorCodes.MaterialAlreadyRecorded, "This material is already recorded on the project; correct the existing record.");
            if (ex.Kind == PersistenceConflictException.UniqueViolation && ex.Constraint?.Contains("request_key", StringComparison.OrdinalIgnoreCase) == true)
                return Fail(RequestKeyRace, "A request with the same idempotency key committed meanwhile.");
            if (ex.Kind == PersistenceConflictException.UniqueViolation && ex.Constraint?.Contains("evidence", StringComparison.OrdinalIgnoreCase) == true)
                return Fail(FileErrorCodes.AlreadyLinked, "This photo is already used as evidence.");
            return Fail(InstallationErrorCodes.StaleRevision, "The project changed meanwhile. Reload and try again.");
        }
    }

    private static async Task<OperationResult<TView>> ThenAsync<TView>(OperationResult<bool> result, Func<Task<TView>> view)
        => result.Succeeded ? OperationResult<TView>.Ok(await view()) : result.As<TView>();

    private static bool SameZone(SiteCoverage a, SiteCoverage b) => a.Zone?.Id == b.Zone?.Id;

    private static IReadOnlySet<Guid>? Ignore(InstallationAssignment? current) => current is null ? null : new HashSet<Guid> { current.Id };

    /// <summary>
    /// Items that keep work from starting: a legal document the survey requires for this site (<see cref="DefaultInstallationPlan.RequiredDocuments"/>) that is
    /// neither SATISFIED nor exempted under an approved rule with a document, whatever its stored flag (waived with a note only is not enough); and any
    /// other item a Manager marked required that is still PENDING. A document the survey did not require and the retired readiness items
    /// (<see cref="DefaultInstallationPlan.RetiredReadinessCodes"/>, history on older projects) never block.
    /// </summary>
    private List<string> BlockingChecklist(IReadOnlyList<InstallationChecklistItem> items, CustomerContracts.SurveyConclusion? survey)
    {
        var required = DefaultInstallationPlan.RequiredDocuments(survey?.Permits);
        return items.Where(i => !DefaultInstallationPlan.RetiredReadinessCodes.Contains(i.Code)
                                && (!DefaultInstallationPlan.IsDocument(i.Code) || required.Contains(i.Code)))
            .Where(i => DefaultInstallationPlan.IsDocument(i.Code)
                ? !(i.Status == ChecklistStatuses.Satisfied || (i.Status == ChecklistStatuses.NotApplicable && i.EvidenceFileId is not null
                    && !string.IsNullOrWhiteSpace(i.Note) && options.ExemptiblePrerequisiteCodes.Contains(i.Code, StringComparer.Ordinal)))
                : i.IsRequired && i.Status == ChecklistStatuses.Pending)
            .Select(i => i.Code).ToList();
    }

    /// <summary>The contractual (policy snapshot) duration replaces the catalog duration; its start keeps the existing acceptance / activation rule.</summary>
    private static InstalledAsset WithContractualWarranty(InstalledAsset asset, int months)
    {
        asset.WarrantyMonths = months;
        asset.WarrantySource = EquipmentWarrantySources.CatalogProduct;
        return asset;
    }

    /// <summary>Approval times in the business time zone; the customer sees the Manager's reason but no staff identity.</summary>
    private EquipmentComparisonView LocalSteps(EquipmentComparisonView view, bool forCustomer = false) => view with
    {
        ManagerApproval = view.ManagerApproval is { } m ? m with { At = Local(m.At)!.Value, ActorUserId = forCustomer ? null : m.ActorUserId } : null,
        CustomerApproval = view.CustomerApproval is { } c ? c with { At = Local(c.At)!.Value } : null,
    };

    private DateTimeOffset? Local(DateTimeOffset? instant) => instant is { } value ? TimeZoneInfo.ConvertTime(value, calendar.TimeZone) : null;

    private async Task<IReadOnlyList<EvidenceView>> EvidenceAsync(Guid projectId, CancellationToken cancellationToken)
        => (await unitOfWork.GetEvidenceAsync(projectId, cancellationToken)).OrderBy(e => e.Round).ThenBy(e => e.AddedAt)
            .Select(e => new EvidenceView(e.Id, e.FileId, e.Round, e.Caption, Local(e.AddedAt)!.Value)).ToList();

    /// <summary>Acceptance rounds; <see cref="AcceptanceView.DecidedBy"/> tells a customer decision from a Manager's return to rework (no staff identity).</summary>
    private async Task<IReadOnlyList<AcceptanceView>> AcceptancesAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var customer = (await unitOfWork.FindProjectAsync(projectId, false, cancellationToken))?.CustomerUserId;
        return (await unitOfWork.GetAcceptancesAsync(projectId, false, cancellationToken)).OrderBy(a => a.Round)
            .Select(a => new AcceptanceView(a.Round, Local(a.RequestedAt)!.Value, a.CompletionReport, a.Decision, Local(a.DecidedAt), a.Reason,
                a.DecidedByUserId is not { } by ? null : by == customer ? AcceptanceDeciders.Customer : AcceptanceDeciders.Staff)).ToList();
    }

    private async Task<IReadOnlyList<AssetView>> AssetsAsync(Guid projectId, CancellationToken cancellationToken)
        => (await unitOfWork.GetAssetsAsync(projectId, cancellationToken))
            .Select(a => new AssetView(a.Id, a.AssetType, a.ProductId, a.Manufacturer, a.Model, a.SerialNumber, a.PositionCode, a.WarrantyMonths, a.Quantity, Local(a.RegisteredAt))).ToList();

    private async Task<InstallationStaffView> StaffViewAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var p = (await unitOfWork.FindProjectAsync(projectId, false, cancellationToken))!;
        var assignments = (await unitOfWork.GetAssignmentsAsync(projectId, false, cancellationToken)).OrderBy(a => a.AssignedAt).ToList();
        var names = await unitOfWork.GetUserNamesAsync(assignments.Select(a => a.TechnicianUserId).Distinct().ToList(), cancellationToken);
        var current = assignments.FirstOrDefault(a => AssignmentStatuses.IsCurrent(a.Status));
        var zone = p.OperationalZoneId is { } zoneId ? await unitOfWork.GetZoneSummaryAsync(zoneId, cancellationToken) : null;
        return new InstallationStaffView(p.Id, p.ContractId, p.SurveyRequestId, p.CustomerUserId, p.Status, zone,
            current is null ? null : new ResponsibleTechnicianView(current.TechnicianUserId, names.GetValueOrDefault(current.TechnicianUserId, ""), current.Status, Local(current.RespondedAt)),
            Local(p.ScheduledStartsAt), Local(p.ScheduledEndsAt), p.PlannedStartDate, p.PlannedEndDate, Local(p.StartedAt), Local(p.AcceptanceRequestedAt),
            Local(p.CompletedAt), Local(p.HandoverAt), Local(p.CancelledAt), p.CancellationReason, p.DisplayRound, p.Revision,
            await unitOfWork.GetSiteAsync(p.PropertySiteId, p.CustomerUserId, cancellationToken),
            assignments.Select(a => new AssignmentView(a.Id, a.TechnicianUserId, names.GetValueOrDefault(a.TechnicianUserId, ""), Local(a.StartsAt)!.Value, Local(a.EndsAt)!.Value,
                a.Status, a.AssignedByUserId, Local(a.AssignedAt)!.Value, a.AssignmentReason, Local(a.RespondedAt), a.ResponseReason, Local(a.ClosedAt),
                // HoldsSchedule: the assignment still reserves technician time (current and its work not reported); history rows never do.
                Local(a.WorkReportedAt), AssignmentStatuses.IsCurrent(a.Status) && a.WorkReportedAt is null)).ToList(),
            await EvidenceAsync(projectId, cancellationToken), await AssetsAsync(projectId, cancellationToken), await AcceptancesAsync(projectId, cancellationToken),
            (await unitOfWork.GetChecklistAsync(projectId, false, cancellationToken))
                .Select(i => new ChecklistItemView(i.Id, i.Code, i.Title, i.IsRequired, i.Status, i.EvidenceFileId, i.Note, Local(i.VerifiedAt))).ToList(),
            (await unitOfWork.GetEventsAsync(projectId, cancellationToken))
                .Select(e => new InstallationEventView(e.EventType, e.ActorUserId, e.FromStatus, e.ToStatus, e.Detail, Local(e.CreatedAt)!.Value)).ToList(),
            LocalSteps(await EquipmentComparisonAsync(p, cancellationToken)) with { History = await SubstitutionHistoryAsync(projectId, cancellationToken) },
            await StartConditionsAsync(p, current?.Status == AssignmentStatuses.Accepted ? current : null, cancellationToken));
    }

    private async Task<InstallationTechnicianView> TechnicianViewAsync(Guid projectId, InstallationAssignment assignment, CancellationToken cancellationToken)
    {
        var p = (await unitOfWork.FindProjectAsync(projectId, false, cancellationToken))!;
        var involved = assignment.Status is AssignmentStatuses.Pending or AssignmentStatuses.Accepted or AssignmentStatuses.Completed;
        // Same rules, same order as StartProjectAsync (the scheduled dates do not block a start; no Manager readiness approval exists).
        var conditions = await StartConditionsAsync(p, assignment.Status == AssignmentStatuses.Accepted ? assignment : null, cancellationToken);
        string? blocked = null;
        if (assignment.Status != AssignmentStatuses.Accepted) blocked = InstallationErrorCodes.AssignmentNotAccepted;
        else if (p.Status != InstallationStatuses.Scheduled) blocked = InstallationErrorCodes.InvalidState;
        else blocked = conditions.BlockedReason;
        var zone = p.OperationalZoneId is { } zoneId ? await unitOfWork.GetZoneSummaryAsync(zoneId, cancellationToken) : null;
        return new InstallationTechnicianView(p.Id, p.Status, assignment.Status, assignment.Id, Local(assignment.StartsAt)!.Value, Local(assignment.EndsAt)!.Value,
            zone?.Name, involved ? await unitOfWork.GetSiteAsync(p.PropertySiteId, p.CustomerUserId, cancellationToken) : null,
            Local(p.StartedAt), Local(p.AcceptanceRequestedAt), Local(p.CompletedAt), p.DisplayRound, p.Revision, blocked is null, blocked,
            involved ? await EvidenceAsync(projectId, cancellationToken) : [],
            involved ? await AssetsAsync(projectId, cancellationToken) : [],
            involved ? await AcceptancesAsync(projectId, cancellationToken) : [],
            involved ? LocalSteps(await EquipmentComparisonAsync(p, cancellationToken)) : null, options.RequirePanelAndInverterAssets,
            Local(assignment.WorkReportedAt),
            p.Status == InstallationStatuses.ReworkRequired && AssignmentStatuses.IsCurrent(assignment.Status) && assignment.WorkReportedAt is not null,
            involved ? conditions : null);
    }

    private async Task<InstallationCustomerView> CustomerViewAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var p = (await unitOfWork.FindProjectAsync(projectId, false, cancellationToken))!;
        string? technician = null;
        if (p.TechnicianAcceptedAt is not null && p.ResponsibleTechnicianUserId is { } t)
            technician = (await unitOfWork.GetUserNamesAsync([t], cancellationToken)).GetValueOrDefault(t);
        var scheduled = p.Status is not (InstallationStatuses.PendingAssignment or InstallationStatuses.Cancelled);
        return new InstallationCustomerView(p.Id, p.ContractId, p.Status, scheduled ? Local(p.ScheduledStartsAt) : null, scheduled ? Local(p.ScheduledEndsAt) : null,
            technician, Local(p.StartedAt), Local(p.AcceptanceRequestedAt), Local(p.CompletedAt), Local(p.HandoverAt), Local(p.CancelledAt), p.DisplayRound, p.Revision,
            await EvidenceAsync(projectId, cancellationToken), await AssetsAsync(projectId, cancellationToken), await AcceptancesAsync(projectId, cancellationToken),
            LocalSteps(await EquipmentComparisonAsync(p, cancellationToken), forCustomer: true));
    }

    /// <summary>Scheduled start in the business time zone for customer messages (the fallback never happens for an assigned project).</summary>
    private string When(DateTimeOffset? scheduledStartsAt, DateTimeOffset now) => DisplayTime.Format(scheduledStartsAt ?? now, calendar.TimeZone);

    private void Event(Guid projectId, string type, Guid actor, string? from, string? to, string? detail, DateTimeOffset now)
        => unitOfWork.Add(new InstallationEvent
        {
            Id = Guid.NewGuid(), ProjectId = projectId, EventType = type, ActorUserId = actor, FromStatus = from == to ? null : from, ToStatus = from == to ? null : to,
            Detail = Trim(detail, 500), CreatedAt = now,
        });

    private static string IneligibleMessage(string reason) => reason switch
    {
        EligibilityReasons.OutsideZone => "The technician is not a member of the site's operational zone.",
        EligibilityReasons.OutsideWorkingHours => "The interval is outside the technician's working days or hours.",
        EligibilityReasons.OnLeave => "The technician is on leave during the interval.",
        EligibilityReasons.ScheduleConflict => "The technician has another survey appointment or installation within the buffer of this interval.",
        EligibilityReasons.SchedulingDisabled => "Scheduling is disabled for the technician.",
        _ => "The technician is not an active technician.",
    };

    private static OperationResult<T> Ineligible<T>(Guid technicianUserId, string name, string reason)
        => OperationResult<T>.Fail(reason, IneligibleMessage(reason), new { technicianUserId, technicianName = name });

    private static OperationResult<bool> Fail(string code, string message) => OperationResult<bool>.Fail(code, message);
    private static OperationResult<T> NotFound<T>() => OperationResult<T>.Fail(InstallationErrorCodes.ProjectNotFound, "Project was not found.");
    private static string? Trim(string? value, int max) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().Length > max ? value.Trim()[..max] : value.Trim();
}
