using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Scheduling.Domain;
using SmartSolar.Modules.SystemSettings;

namespace SmartSolar.Modules.AfterSales;

/// <summary>A customer-reported fault. Only the project and a description are required; the faulty asset is optional.</summary>
public sealed record CreateFaultInput(Guid ProjectId, string? Description, Guid? SuspectedAssetId, IReadOnlyList<Guid>? EvidenceFileIds,
    Guid? WarrantySourceRequestId, string? DisasterType, DateTimeOffset? IncidentOccurredAt);

/// <summary>
/// Customer side of Flow 3. Every operation checks that the caller owns the installation / request (otherwise 404, no existence
/// disclosure). Only the customer creates their requests and only the customer accepts completed work.
/// </summary>
public sealed class ServiceCustomerHandlers(
    IAfterSalesUnitOfWork data,
    FileService files,
    ISchedulingPolicyProvider policies,
    WorkingCalendar calendar,
    AfterSalesViews views,
    TimeProvider time)
{
    // ================================================================== installations and warranty

    /// <summary>Installation warranty (from handover, months copied into the contract), assets and purchased packages of an owned installation.</summary>
    public async Task<OperationResult<WarrantyView>> GetWarrantyAsync(Guid customerUserId, Guid projectId, CancellationToken cancellationToken)
    {
        var installation = await data.GetInstallationAsync(projectId, cancellationToken);
        if (installation is null || installation.CustomerUserId != customerUserId)
            return OperationResult<WarrantyView>.Fail(AfterSalesErrorCodes.ProjectNotFound, "Installation was not found.");
        var endsAt = WarrantyEnd(installation);
        // Each device with its serial; a device away for off-site repair shows UNDER_REPAIR and its label (Đang bảo hành / Đang sửa chữa).
        var assets = await views.AssetsWithOffSiteAsync(await data.ListAssetsAsync(projectId, false, cancellationToken), cancellationToken);
        var subscriptions = new List<SubscriptionView>();
        foreach (var s in await data.ListSubscriptionsForContractAsync(installation.ContractId, false, cancellationToken))
            subscriptions.Add(await views.SubscriptionAsync(s, cancellationToken));
        var underWarranty = endsAt is { } end && end > time.GetUtcNow();
        var status = installation.HandoverAt is null ? InstallationWarrantyStatuses.NotHandedOver
            : installation.WarrantyMonths is null ? InstallationWarrantyStatuses.NotRecorded
            : underWarranty ? InstallationWarrantyStatuses.Active : InstallationWarrantyStatuses.Expired;
        return OperationResult<WarrantyView>.Ok(new WarrantyView(projectId, installation.HandoverAt, installation.WarrantyMonths, endsAt, underWarranty, assets,
            subscriptions, status));
    }

    /// <summary>Handover + warranty months (contract snapshot); null when the project is not handed over or the contract has no warranty months.</summary>
    private DateTimeOffset? WarrantyEnd(InstallationFacts installation)
        => installation.HandoverAt is { } handover && installation.WarrantyMonths is { } months ? AfterSalesRules.AddMonths(handover, months, calendar.TimeZone) : null;

    // ================================================================== fault requests

    /// <summary>
    /// Creates a FAULT request for an owned, handed-over installation. Warranty eligibility is frozen now (the submission time decides,
    /// not later processing). Other open requests of the same installation are returned as a non-blocking duplicate warning. A disaster
    /// claim is linked to the protection term that covered the incident date; when none did, the claim is stored as NOT_ELIGIBLE.
    /// </summary>
    public async Task<OperationResult<ServiceRequestView>> CreateFaultAsync(Guid customerUserId, CreateFaultInput input, CancellationToken cancellationToken,
        Guid? originRequestId = null)
    {
        var description = Text.Trim(input.Description, 2000);
        if (description is null || description.Length < 5) return Invalid("description", "Describe the problem (at least 5 characters).");
        var installation = await OwnedHandedOverAsync(customerUserId, input.ProjectId, cancellationToken);
        if (!installation.Succeeded) return installation.As<ServiceRequestView>();
        var facts = installation.Value!;
        if (input.SuspectedAssetId is { } assetId && (await data.FindAssetAsync(assetId, false, cancellationToken))?.ProjectId != facts.ProjectId)
            return Invalid("suspectedAssetId", "The equipment does not belong to this installation.");

        var now = time.GetUtcNow();
        var warrantyEnd = WarrantyEnd(facts);
        var withinRepairWarranty = false;
        if (input.WarrantySourceRequestId is { } sourceId)
        {
            var source = await data.FindRequestAsync(sourceId, false, cancellationToken);
            if (source is null || source.ProjectId != facts.ProjectId) return Invalid("warrantySourceRequestId", "The earlier repair was not found on this installation.");
            withinRepairWarranty = source.RepairWarrantyEndsAt is { } repairEnd && repairEnd > now;
        }

        DisasterClaim? claim = null;
        if (input.DisasterType is not null)
        {
            if (!DisasterTypes.All.Contains(input.DisasterType)) return Invalid("disasterType", $"Use one of {string.Join(", ", DisasterTypes.All)}.");
            if (input.IncidentOccurredAt is not { } incident || incident > now) return Invalid("incidentOccurredAt", "Give the date the incident happened (not in the future).");
            claim = await NewClaimAsync(facts.ContractId, input.DisasterType, incident.ToUniversalTime(), now, cancellationToken, input.SuspectedAssetId, facts.ProjectId);
        }

        var evidence = await VerifiedEvidenceAsync(customerUserId, input.EvidenceFileIds ?? [], cancellationToken);
        if (!evidence.Succeeded) return evidence.As<ServiceRequestView>();

        var request = new ServiceRequest
        {
            Id = Guid.NewGuid(), RequestNumber = AfterSalesWorkflow.NewRequestNumber(now), Kind = ServiceRequestKinds.Fault, Status = ServiceRequestStatuses.Submitted,
            CustomerUserId = customerUserId, ProjectId = facts.ProjectId, PropertySiteId = facts.PropertySiteId, Description = description,
            SuspectedAssetId = input.SuspectedAssetId, InstallationWarrantyEndsAt = warrantyEnd, WithinInstallationWarranty = warrantyEnd is { } end && end > now,
            WarrantySourceRequestId = input.WarrantySourceRequestId, WithinRepairWarranty = withinRepairWarranty, OriginRequestId = originRequestId,
            CreatedAt = now, UpdatedAt = now,
        };
        await data.ExecuteInTransactionAsync<bool>(async token =>
        {
            data.Add(request);
            if (claim is not null)
            {
                claim.RequestId = request.Id;
                data.Add(claim);
            }
            foreach (var fileId in evidence.Value!)
                data.Add(new ServiceEvidence { Id = Guid.NewGuid(), RequestId = request.Id, FileId = fileId, AddedByUserId = customerUserId, AddedAt = now });
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "REQUEST_CREATED", customerUserId,
                $"warranty until {warrantyEnd:O}; within warranty: {request.WithinInstallationWarranty}" + (claim is null ? "" : $"; disaster claim {claim.Status}"), now);
            AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Admin, token), "FAULT_REPORTED",
                $"New fault request {request.RequestNumber}.", now, request.Id);
            await data.SaveChangesAsync(token);
            return (true, true);
        }, cancellationToken);
        return OperationResult<ServiceRequestView>.Ok(await views.RequestAsync(request, forStaff: false, cancellationToken));
    }

    /// <summary>The term that covered the incident (continues to apply after it expires or is renewed), or a NOT_ELIGIBLE claim with the reason.</summary>
    /// <remarks>
    /// An installation-wide (legacy) term covers every panel. A PANEL-scope term covers only its allocated panel rows: the request must name the damaged
    /// panel (<c>suspectedAssetId</c>) and that panel must be allocated to the term — a panel never borrows another panel's coverage. Limits are the
    /// term's own (never multiplied by panels).
    /// </remarks>
    private async Task<DisasterClaim> NewClaimAsync(Guid contractId, string disasterType, DateTimeOffset incidentAt, DateTimeOffset now, CancellationToken token,
        Guid? suspectedAssetId = null, Guid? projectId = null)
    {
        var terms = (await data.ListSubscriptionsForContractAsync(contractId, false, token))
            .Where(s => s.Kind == ServicePackageKinds.DisasterProtection && s.StartsAt is not null && s.Status is SubscriptionStatuses.Active or SubscriptionStatuses.Expired)
            .Where(t => t.StartsAt <= incidentAt && incidentAt < t.EndsAt)
            .ToList();
        var covering = terms.FirstOrDefault(t => t.CoverageScope == CoverageScopes.Installation);
        ServiceCoverageAllocation? allocation = null;
        string? scopeProblem = null;
        var panelTerms = terms.Where(t => t.CoverageScope == CoverageScopes.Panel).ToList();
        if (covering is null && panelTerms.Count > 0)
        {
            if (suspectedAssetId is not { } assetId)
            {
                // Full-contract protection (2026-12-10): a PANEL term holding every active panel unit of the installation covers the incident without a
                // named panel; the technician identifies the damaged equipment and the Manager decides each item against the term's allocations.
                covering = await FullContractTermAsync(panelTerms, projectId, token);
                if (covering is null)
                    scopeProblem = "Per-panel protection: identify the damaged panel (suspectedAssetId) so the claim is assessed under the term that covers it.";
            }
            else
            {
                allocation = (await data.ListCoverageAllocationsAsync(panelTerms.Select(t => t.Id).ToList(), token)).FirstOrDefault(a => a.InstalledAssetId == assetId);
                covering = allocation is null ? null : panelTerms.First(t => t.Id == allocation.SubscriptionId);
                if (allocation is null) scopeProblem = "The damaged panel is not covered by any per-panel disaster-protection term at the incident date.";
            }
        }
        var problem = scopeProblem ?? (covering is null ? "No disaster-protection term covered the incident date."
            : AfterSalesRules.DisasterIneligibility(covering, disasterType, incidentAt, now));
        return new DisasterClaim
        {
            Id = Guid.NewGuid(), SubscriptionId = covering?.Id, CoverageAllocationId = allocation?.Id, DisasterType = disasterType, IncidentOccurredAt = incidentAt,
            Status = problem is null ? ClaimStatuses.Submitted : ClaimStatuses.NotEligible, DecisionReason = problem,
            CoveragePercent = covering?.CoveragePercent ?? 0, PerIncidentLimit = covering?.PerIncidentLimit ?? 0, CreatedAt = now, UpdatedAt = now,
        };
    }

    /// <summary>The PANEL-scope term whose allocations hold every active panel unit of the installation (full-contract coverage), or null.</summary>
    private async Task<ServiceSubscription?> FullContractTermAsync(IReadOnlyList<ServiceSubscription> panelTerms, Guid? projectId, CancellationToken token)
    {
        if (projectId is not { } project) return null;
        var active = PanelCoverageRules.ActivePanels(await data.ListAssetsAsync(project, false, token)).ToList();
        if (active.Count == 0) return null;
        var allocations = await data.ListCoverageAllocationsAsync(panelTerms.Select(t => t.Id).ToList(), token);
        return panelTerms.FirstOrDefault(t =>
        {
            var held = allocations.Where(a => a.SubscriptionId == t.Id).GroupBy(a => a.InstalledAssetId).ToDictionary(g => g.Key, g => g.Sum(a => a.UnitCount));
            return active.All(a => held.GetValueOrDefault(a.Id) >= a.Quantity);
        });
    }

    /// <summary>The customer asks to handle a problem the technician noticed during maintenance: a separate FAULT request linked to that visit.</summary>
    public async Task<OperationResult<ServiceRequestView>> ReportFaultFromMaintenanceAsync(Guid customerUserId, Guid maintenanceRequestId, string? description,
        CancellationToken cancellationToken)
    {
        var maintenance = await OwnedAsync(customerUserId, maintenanceRequestId, cancellationToken);
        if (maintenance is null || maintenance.Kind == ServiceRequestKinds.Fault) return NotFound();
        var finding = (await data.ListVisitsAsync(maintenance.Id, false, cancellationToken)).LastOrDefault(v => v.FindingNote is not null)?.FindingNote;
        var text = Text.Trim(description, 2000) ?? (finding is null ? null : $"Found during maintenance: {finding}");
        return await CreateFaultAsync(customerUserId, new CreateFaultInput(maintenance.ProjectId, text, null, null, null, null, null), cancellationToken, maintenance.Id);
    }

    public async Task<IReadOnlyList<ServiceRequestSummary>> ListAsync(Guid customerUserId, CancellationToken cancellationToken)
        => (await data.ListRequestsAsync(new RequestFilter(CustomerUserId: customerUserId), cancellationToken)).Select(views.Summary).ToList();

    public async Task<OperationResult<ServiceRequestView>> GetAsync(Guid customerUserId, Guid requestId, CancellationToken cancellationToken)
        => await OwnedAsync(customerUserId, requestId, cancellationToken) is { } request
            ? OperationResult<ServiceRequestView>.Ok(await views.RequestAsync(request, forStaff: false, cancellationToken))
            : NotFound();

    // ================================================================== cancellation

    /// <summary>
    /// Free work not started yet (no visit in progress, nothing paid): cancelled at once with the reason (open visit, quotations and tasks are
    /// released). Paid work not started: a cancellation REQUEST that a Manager decides (paid work is never cancelled with a refund in the application). Started work: the
    /// customer cannot cancel online. Maintenance appointments can be changed only until the configured lead time before their start.
    /// </summary>
    public async Task<OperationResult<ServiceRequestView>> CancelAsync(Guid customerUserId, Guid requestId, string? reason, CancellationToken cancellationToken)
    {
        var why = Text.Trim(reason, 1000);
        if (why is null) return Fail(AfterSalesErrorCodes.ReasonRequired, "A cancellation reason is required.");
        if (await OwnedAsync(customerUserId, requestId, cancellationToken) is null) return NotFound();
        var policy = await policies.GetAsync(cancellationToken);
        try
        {
            var result = await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                var request = (await data.FindRequestAsync(requestId, true, token))!;
                var now = time.GetUtcNow();
                if (ServiceRequestStatuses.IsFinal(request.Status)) return (Bad("The request is already closed."), false);
                if (request.CancellationRequestedAt is not null) return (Bad("A cancellation request is already waiting for a Manager."), false);
                if (await data.HasEquipmentOffSiteAsync(requestId, token))
                    return (OperationResult<bool>.Fail(AfterSalesErrorCodes.EquipmentOffSite, "Your devices are with us for repair; please contact us to cancel."), false);
                if (await data.HasCashReceiptUnderReviewAsync(requestId, token))
                    return (OperationResult<bool>.Fail(Payments.CashReceiptErrorCodes.UnderReview,
                        "The technician sent the receipt of the cash you paid; it is being checked. Please contact us to cancel."), false);
                var visits = await data.ListVisitsAsync(requestId, false, token);
                if (visits.Any(v => v.Status is VisitStatuses.InProgress) || request.Status is ServiceRequestStatuses.InProgress
                        or ServiceRequestStatuses.PendingCustomerAcceptance or ServiceRequestStatuses.Disputed or ServiceRequestStatuses.ReworkRequired)
                    return (Bad("Work has started; please contact us so a Manager can review a stop."), false);
                if (request.Kind != ServiceRequestKinds.Fault
                    && visits.FirstOrDefault(v => v.Status == VisitStatuses.Scheduled) is { } scheduled
                    && scheduled.StartsAt < now.AddHours(policy.Get(AfterSalesSettingKeys.AppointmentChangeLeadHours)))
                    return (OperationResult<bool>.Fail(AfterSalesErrorCodes.ChangeTooLate,
                        $"Appointments can be changed online until {policy.Get(AfterSalesSettingKeys.AppointmentChangeLeadHours)} hours before the start."), false);

                if ((await data.ListQuotationsAsync(requestId, false, token)).Any(q => q.Status == QuotationStatuses.Paid))
                {
                    // Paid work: a Manager decides (and may keep documented non-recoverable costs).
                    request.CancellationRequestedAt = now;
                    request.CancellationReason = why;
                    request.UpdatedAt = now;
                    request.Revision++;
                    AfterSalesHistory.Record(data, EventSubjects.Request, requestId, "CANCELLATION_REQUESTED", customerUserId, why, now);
                    AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Manager, token), "CANCELLATION_REQUESTED",
                        $"{request.RequestNumber}: the customer asks to cancel paid work.", now, requestId);
                }
                else
                {
                    await AfterSalesWorkflow.CancelOpenVisitsAsync(data, requestId, "cancelled by customer", now, token);
                    foreach (var quotation in (await data.ListQuotationsAsync(requestId, true, token)).Where(q => QuotationStatuses.IsOpen(q.Status)))
                        await AfterSalesWorkflow.CloseQuotationAsync(data, quotation, QuotationStatuses.Cancelled, ItemStatuses.Declined, customerUserId, now, token);
                    await AfterSalesWorkflow.CloseTasksAsync(data, requestId, now, token);
                    await FreeEntitlementAsync(request, now, token);
                    request.CancellationReason = why;
                    request.CancelledAt = now;
                    AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.Cancelled, customerUserId, why, now);
                }
                await data.SaveChangesAsync(token);
                return (OperationResult<bool>.Ok(true), true);
            }, cancellationToken);
            return result.Succeeded ? await GetAsync(customerUserId, requestId, cancellationToken) : result.As<ServiceRequestView>();
        }
        catch (PersistenceConflictException)
        {
            return Fail(AfterSalesErrorCodes.StaleRevision, "The request changed meanwhile. Reload and try again.");
        }
    }

    // ================================================================== completion

    /// <summary>
    /// The customer's final decision on completed work (only the customer can accept). Acceptance closes the request and, in the same
    /// transaction: consumes the maintenance visit, finalizes reserved disaster support of paid quotations, and activates replacement
    /// equipment (the replaced asset is kept as history). A rejection needs a reason and goes to a Manager.
    /// </summary>
    public async Task<OperationResult<ServiceRequestView>> DecideCompletionAsync(Guid customerUserId, Guid requestId, bool accept, string? reason,
        IReadOnlyList<Guid>? evidenceFileIds, CancellationToken cancellationToken)
    {
        var why = Text.Trim(reason, 1000);
        if (!accept && why is null) return Fail(AfterSalesErrorCodes.ReasonRequired, "Tell us what is wrong with the work.");
        if (await OwnedAsync(customerUserId, requestId, cancellationToken) is null) return NotFound();
        var evidence = await VerifiedEvidenceAsync(customerUserId, evidenceFileIds ?? [], cancellationToken);
        if (!evidence.Succeeded) return evidence.As<ServiceRequestView>();
        try
        {
            var result = await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                var request = (await data.FindRequestAsync(requestId, true, token))!;
                if (request.Status != ServiceRequestStatuses.PendingCustomerAcceptance) return (Bad("Nothing is waiting for your acceptance."), false);
                if (accept && await data.HasEquipmentOffSiteAsync(requestId, token))
                    return (OperationResult<bool>.Fail(AfterSalesErrorCodes.EquipmentOffSite, "A device of this request has not been returned and reinstalled yet."), false);
                if (accept && await UnrepairedReceiptProblemAsync(request, token) is { } receiptProblem) return (receiptProblem, false);
                var now = time.GetUtcNow();
                request.CustomerDecisionReason = why;
                foreach (var fileId in evidence.Value!)
                    data.Add(new ServiceEvidence { Id = Guid.NewGuid(), RequestId = requestId, FileId = fileId, Caption = "customer", AddedByUserId = customerUserId, AddedAt = now });
                if (!accept)
                {
                    AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.Disputed, customerUserId, why, now);
                    AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Manager, token), "COMPLETION_REJECTED",
                        $"{request.RequestNumber}: the customer rejected the work.", now, requestId);
                }
                else
                {
                    await FinalizeAcceptedAsync(request, customerUserId, now, token);
                    request.CompletedAt = now;
                    AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.Completed, customerUserId, "accepted by customer", now);
                }
                await data.SaveChangesAsync(token);
                return (OperationResult<bool>.Ok(true), true);
            }, cancellationToken);
            return result.Succeeded ? await GetAsync(customerUserId, requestId, cancellationToken) : result.As<ServiceRequestView>();
        }
        catch (PersistenceConflictException)
        {
            return Fail(AfterSalesErrorCodes.StaleRevision, "The request changed meanwhile. Reload and try again.");
        }
    }

    /// <summary>
    /// Technician-led closure (2026-11-18): after the work report the customer checks the result with the technician on site; the technician records
    /// the customer's confirmation with their own account (note required: what was checked / said; optional verified SERVICE_EVIDENCE photos, e.g. the
    /// signed service report). Same effect as the customer's acceptance — maintenance visit consumed, disaster support consumed — and COMPLETED, so the
    /// customer never has to open the app to close it. Only a technician with a live visit on the request; anyone else gets 404. A customer who
    /// disagrees is not recorded here: the request stays waiting (the customer may dispute it in the app, or a Manager follows up).
    /// </summary>
    public async Task<OperationResult<ServiceRequestView>> ConfirmCompletionOnSiteAsync(Guid technicianUserId, Guid requestId, string? note,
        IReadOnlyList<Guid>? evidenceFileIds, CancellationToken cancellationToken)
    {
        var why = Text.Trim(note, 1000);
        if (why is null) return Fail(AfterSalesErrorCodes.ReasonRequired, "Record how the customer confirmed the result on site.");
        var request = await data.FindRequestAsync(requestId, false, cancellationToken);
        var assigned = request is not null && (await data.ListVisitsAsync(requestId, false, cancellationToken))
            .Any(v => v.TechnicianUserId == technicianUserId && v.Status is not (VisitStatuses.Declined or VisitStatuses.Cancelled));
        if (!assigned) return NotFound();
        var evidence = await VerifiedEvidenceAsync(technicianUserId, evidenceFileIds ?? [], cancellationToken);
        if (!evidence.Succeeded) return evidence.As<ServiceRequestView>();
        try
        {
            var result = await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                var tracked = (await data.FindRequestAsync(requestId, true, token))!;
                if (tracked.Status != ServiceRequestStatuses.PendingCustomerAcceptance) return (Bad("The work is not waiting for the customer's confirmation."), false);
                if (await data.HasEquipmentOffSiteAsync(requestId, token))
                    return (OperationResult<bool>.Fail(AfterSalesErrorCodes.EquipmentOffSite, "A device of this request has not been returned and reinstalled yet."), false);
                if (await UnrepairedReceiptProblemAsync(tracked, token) is { } receiptProblem) return (receiptProblem, false);
                var now = time.GetUtcNow();
                foreach (var fileId in evidence.Value!)
                    data.Add(new ServiceEvidence { Id = Guid.NewGuid(), RequestId = requestId, FileId = fileId, Caption = "on-site confirmation", AddedByUserId = technicianUserId, AddedAt = now });
                await FinalizeAcceptedAsync(tracked, technicianUserId, now, token);
                tracked.CompletedAt = now;
                AfterSalesHistory.Record(data, EventSubjects.Request, requestId, "COMPLETION_CONFIRMED_ON_SITE", technicianUserId, why, now);
                AfterSalesWorkflow.Move(data, tracked, ServiceRequestStatuses.Completed, technicianUserId, "confirmed by the customer on site (recorded by the technician)", now);
                await data.SaveChangesAsync(token);
                return (OperationResult<bool>.Ok(true), true);
            }, cancellationToken);
            return result.Succeeded
                ? OperationResult<ServiceRequestView>.Ok(await views.RequestAsync((await data.FindRequestAsync(requestId, false, cancellationToken))!, true, cancellationToken))
                : result.As<ServiceRequestView>();
        }
        catch (PersistenceConflictException)
        {
            return Fail(AfterSalesErrorCodes.StaleRevision, "The request changed meanwhile. Reload and try again.");
        }
    }

    /// <summary>
    /// Unrepaired returns (2026-12-12) are closed by the customer's receipt confirmation, never by an acceptance of repaired work: a request whose outcome is
    /// RETURNED_UNREPAIRED is not accepted, and a mixed request is accepted only after every device returned unrepaired was confirmed as received.
    /// </summary>
    private async Task<OperationResult<bool>?> UnrepairedReceiptProblemAsync(ServiceRequest request, CancellationToken token)
    {
        if (request.Outcome == ServiceOutcomes.ReturnedUnrepaired)
            return OperationResult<bool>.Fail(AfterSalesErrorCodes.ReturnReceiptRequired,
                "Nothing was repaired: confirm that you received the returned device(s) (POST …/pickup-items/{pickupItemId}/return-acknowledgement).");
        var receipts = await data.ListPickupReceiptsAsync(request.Id, false, token);
        var pending = (await data.ListPickupItemsAsync(receipts.Select(r => r.Id).ToList(), false, token))
            .Where(i => i.Status == PickupItemStatuses.Returned && i.UnrepairedReturnAuthorizedAt is not null && i.ReturnAcknowledgedAt is null).ToList();
        return pending.Count == 0 ? null
            : OperationResult<bool>.Fail(AfterSalesErrorCodes.ReturnReceiptRequired,
                "First confirm that you received the device(s) returned unrepaired.", new { pickupItemIds = pending.Select(i => i.Id).ToList() });
    }

    /// <summary>
    /// Moves the replaced panel's remaining protection to its accepted replacement (Business V3): the SAME subscription term, coverage and limits (reserved and
    /// consumed support live on the term, untouched), no new subscription, no extra unit, never both assets at once. DISASTER_PROTECTION allocations always move
    /// for a replacement within the installation; WARRANTY_EXTENSION only for a WARRANTY replacement (a purchased device gets its own product warranty; legacy
    /// replacements of unknown funding keep the extension on the original). Only terms still holding (paid / active / cancellation requested, not ended); an
    /// expired term or a historical claim is never changed. A serialised device's allocation is re-pointed; for a unit of a count-based lot a unit moves only
    /// when the lot's remaining quantity can no longer hold the allocation (i.e. the replaced unit was necessarily covered). Each move is audited.
    /// </summary>
    private async Task TransferCoverageAsync(InstalledAsset replacement, InstalledAsset old, bool fromLot, Guid actorUserId, DateTimeOffset now, CancellationToken token)
    {
        var allocations = await data.ListCoverageAllocationsForAssetAsync(old.Id, true, token);
        if (allocations.Count == 0) return;
        await data.LockContractAsync(allocations[0].ContractId, token);
        var existing = (await data.ListCoverageAllocationsForAssetAsync(replacement.Id, false, token)).Select(a => a.SubscriptionId).ToHashSet();
        foreach (var allocation in allocations.Where(a => a.Kind is ServicePackageKinds.DisasterProtection or ServicePackageKinds.WarrantyExtension).ToList())
        {
            if (allocation.Kind == ServicePackageKinds.WarrantyExtension && replacement.ReplacementFunding != ReplacementFundings.Warranty) continue;
            if (existing.Contains(allocation.SubscriptionId)) continue;   // already moved (idempotent)
            var term = await data.FindSubscriptionAsync(allocation.SubscriptionId, false, token);
            if (term is null || !SubscriptionStatuses.HoldsTerm(term.Status) || term.EndsAt is { } ends && ends <= now) continue;
            string moved;
            if (!fromLot)
            {
                // The original allocation stays on the original panel as ended history (claim references keep their meaning); the same units of the same term
                // continue on the replacement through a new allocation.
                var continued = new ServiceCoverageAllocation
                {
                    Id = Guid.NewGuid(), SubscriptionId = allocation.SubscriptionId, ContractId = allocation.ContractId, InstalledAssetId = replacement.Id,
                    Kind = allocation.Kind, UnitCount = allocation.UnitCount, CreatedAt = now, CoveredSerialNumber = replacement.SerialNumber,
                };
                data.Add(continued);
                allocation.EndedAt = now;
                allocation.TransferredToAllocationId = continued.Id;
                moved = $"allocation {allocation.Id} ended on the original and continued as allocation {continued.Id}";
            }
            else if (allocation.UnitCount > old.Quantity)
            {
                allocation.UnitCount -= 1;
                var unit = new ServiceCoverageAllocation
                {
                    Id = Guid.NewGuid(), SubscriptionId = allocation.SubscriptionId, ContractId = allocation.ContractId, InstalledAssetId = replacement.Id,
                    Kind = allocation.Kind, UnitCount = 1, CreatedAt = now, CoveredSerialNumber = replacement.SerialNumber,
                };
                data.Add(unit);
                moved = $"1 unit of allocation {allocation.Id} moved to allocation {unit.Id}";
            }
            else continue;   // the lot still holds every covered unit: the replaced unit is not shown to have been covered
            existing.Add(allocation.SubscriptionId);
            AfterSalesHistory.Record(data, EventSubjects.Asset, replacement.Id, "COVERAGE_TRANSFERRED_ON_REPLACEMENT", actorUserId,
                $"{allocation.Kind} term {term.Id}: {moved} from asset {old.Id} to {replacement.Id} ({replacement.ReplacementFunding ?? "funding unknown"}); term dates, limits and support unchanged",
                now);
        }
    }

    private async Task FinalizeAcceptedAsync(ServiceRequest request, Guid customerUserId, DateTimeOffset now, CancellationToken token)
    {
        // A maintenance visit counts as used only now (never on silence, absence or a rejected result).
        if (request.MaintenanceEntitlementId is { } entitlementId)
        {
            var entitlement = (await data.FindEntitlementAsync(entitlementId, true, token))!;
            entitlement.Status = EntitlementStatuses.Consumed;
            entitlement.ConsumedAt = now;
            entitlement.UpdatedAt = now;
            entitlement.Revision++;
            AfterSalesHistory.Record(data, EventSubjects.Subscription, entitlement.SubscriptionId, "VISIT_CONSUMED", customerUserId, $"plan month {entitlement.PlanMonth}", now);
        }

        // Reserved disaster support of the paid work becomes consumed support of the term that covered the incident.
        var claim = await data.FindClaimForRequestAsync(request.Id, true, token);
        var term = claim?.SubscriptionId is { } termId ? await data.FindSubscriptionAsync(termId, true, token) : null;
        if (claim is not null && term is not null)
            foreach (var paid in (await data.ListQuotationsAsync(request.Id, false, token)).Where(q => q.Status == QuotationStatuses.Paid && q.DisasterSupportAmount > 0))
                AfterSalesWorkflow.Consume(data, claim, term, paid.DisasterSupportAmount, now);

        // Replacement equipment becomes the active asset; the replaced asset stays as history. When one unit of a lot confirmed by count was
        // replaced, that unit is split off the lot as its own REPLACED row (the installed count of the handover never changes) and the
        // replacement's lineage points at that unit.
        var assets = await data.ListAssetsAsync(request.ProjectId, true, token);
        foreach (var replacement in assets.Where(a => a.ServiceRequestId == request.Id && a.Status == InstalledAssetStatuses.PendingAcceptance))
        {
            replacement.Status = InstalledAssetStatuses.Active;
            // A PURCHASED replacement's agreed product warranty starts at this acceptance. A WARRANTY replacement carries the original's dates and contractual
            // line and never restarts them here, even when the original's start was not recorded yet (it stays unknown until the original's start is known).
            if (replacement.ReplacementFunding != ReplacementFundings.Warranty
                && replacement.WarrantyStartsAt is null && replacement.WarrantyMonths is { } purchasedMonths && replacement.ContractWarrantyItemId is not null)
            {
                replacement.WarrantyStartsAt = now;
                replacement.WarrantyEndsAt = AfterSalesRules.AddMonths(now, purchasedMonths, calendar.TimeZone);
            }
            if (assets.FirstOrDefault(a => a.Id == replacement.ReplacesAssetId) is { } old)
            {
                var fromLot = old.Quantity > 1;
                if (old.Quantity > 1)
                {
                    old.Quantity -= 1;
                    var unit = new InstalledAsset
                    {
                        Id = Guid.NewGuid(), ProjectId = old.ProjectId, AssetType = old.AssetType, ProductId = old.ProductId, Manufacturer = old.Manufacturer, Model = old.Model,
                        SerialNumber = null, Quantity = 1, PositionCode = old.PositionCode, WarrantyMonths = old.WarrantyMonths, WarrantySource = old.WarrantySource,
                        WarrantyStartsAt = old.WarrantyStartsAt, WarrantyEndsAt = old.WarrantyEndsAt, RegisteredByUserId = old.RegisteredByUserId, RegisteredAt = old.RegisteredAt,
                        Status = InstalledAssetStatuses.Replaced, ContractWarrantyItemId = old.ContractWarrantyItemId,
                    };
                    data.Add(unit);
                    replacement.ReplacesAssetId = unit.Id;
                }
                else old.Status = InstalledAssetStatuses.Replaced;
                // Business V3: protection of the replaced panel position continues on the accepted replacement (same transaction, idempotent).
                await TransferCoverageAsync(replacement, old, fromLot, customerUserId, now, token);
            }
            AfterSalesHistory.Record(data, EventSubjects.Asset, replacement.Id, "ASSET_REPLACEMENT_ACTIVATED", customerUserId,
                $"{replacement.SerialNumber} replaces {replacement.ReplacesAssetId}", now);
        }
        await AfterSalesWorkflow.CloseTasksAsync(data, request.Id, now, token);
    }

    // ================================================================== disaster reconsideration and appointments

    /// <summary>Asks once for reconsideration of a rejected disaster claim, with additional evidence.</summary>
    public async Task<OperationResult<ServiceRequestView>> RequestReconsiderationAsync(Guid customerUserId, Guid requestId, string? note,
        IReadOnlyList<Guid>? evidenceFileIds, CancellationToken cancellationToken)
    {
        var text = Text.Trim(note, 1000);
        if (text is null) return Fail(AfterSalesErrorCodes.ReasonRequired, "Explain what the additional evidence shows.");
        if (await OwnedAsync(customerUserId, requestId, cancellationToken) is null) return NotFound();
        var evidence = await VerifiedEvidenceAsync(customerUserId, evidenceFileIds ?? [], cancellationToken);
        if (!evidence.Succeeded) return evidence.As<ServiceRequestView>();
        var result = await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
        {
            var claim = await data.FindClaimForRequestAsync(requestId, true, token);
            if (claim is null || claim.Status != ClaimStatuses.Rejected) return (Bad("Only a rejected disaster claim can be reconsidered."), false);
            if (claim.ReconsiderationRequestedAt is not null) return (OperationResult<bool>.Fail(AfterSalesErrorCodes.ReconsiderationUsed, "Reconsideration was already used."), false);
            var now = time.GetUtcNow();
            claim.Status = ClaimStatuses.ReconsiderationRequested;
            claim.ReconsiderationRequestedAt = now;
            claim.ReconsiderationNote = text;
            claim.UpdatedAt = now;
            claim.Revision++;
            foreach (var fileId in evidence.Value!)
                data.Add(new ServiceEvidence { Id = Guid.NewGuid(), RequestId = requestId, FileId = fileId, Caption = "reconsideration", AddedByUserId = customerUserId, AddedAt = now });
            AfterSalesHistory.Record(data, EventSubjects.Claim, claim.Id, "RECONSIDERATION_REQUESTED", customerUserId, text, now);
            AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Manager, token), "RECONSIDERATION_REQUESTED",
                "A customer asked to reconsider a disaster-protection decision.", now, requestId);
            await data.SaveChangesAsync(token);
            return (OperationResult<bool>.Ok(true), true);
        }, cancellationToken);
        return result.Succeeded ? await GetAsync(customerUserId, requestId, cancellationToken) : result.As<ServiceRequestView>();
    }

    /// <summary>Confirms a visit time the Manager proposed instead of the customer's preferred time.</summary>
    public async Task<OperationResult<ServiceRequestView>> ConfirmAppointmentAsync(Guid customerUserId, Guid requestId, CancellationToken cancellationToken)
    {
        if (await OwnedAsync(customerUserId, requestId, cancellationToken) is null) return NotFound();
        var result = await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
        {
            var visit = (await data.ListVisitsAsync(requestId, true, token)).FirstOrDefault(v => v.Status == VisitStatuses.Scheduled && v.CustomerConfirmationRequired);
            if (visit is null) return (Bad("No proposed appointment is waiting for your confirmation."), false);
            var now = time.GetUtcNow();
            visit.CustomerConfirmedAt ??= now;
            visit.UpdatedAt = now;
            AfterSalesHistory.Record(data, EventSubjects.Request, requestId, "APPOINTMENT_CONFIRMED", customerUserId, $"{visit.StartsAt:O}", now);
            await data.SaveChangesAsync(token);
            return (OperationResult<bool>.Ok(true), true);
        }, cancellationToken);
        return result.Succeeded ? await GetAsync(customerUserId, requestId, cancellationToken) : result.As<ServiceRequestView>();
    }

    // ================================================================== maintenance bookings

    /// <summary>
    /// Books one included maintenance visit for a preferred time (a request, not a confirmed appointment). The time must be at least the
    /// booking lead (default 7 days) ahead, not before the visit's plan-month period, and before the term ends; a missed month may be
    /// booked later while the term is active. Visits never move to another term.
    /// </summary>
    public async Task<OperationResult<ServiceRequestView>> BookMaintenanceAsync(Guid customerUserId, Guid entitlementId, DateTimeOffset preferredStartsAt,
        string? note, CancellationToken cancellationToken)
    {
        var entitlement = await data.FindEntitlementAsync(entitlementId, false, cancellationToken);
        var term = entitlement is null ? null : await data.FindSubscriptionAsync(entitlement.SubscriptionId, false, cancellationToken);
        if (entitlement is null || term is null || term.CustomerUserId != customerUserId)
            return Fail(AfterSalesErrorCodes.EntitlementNotFound, "Maintenance visit was not found.");
        if (term.Status != SubscriptionStatuses.Active || term.ProjectId is null) return Fail(AfterSalesErrorCodes.InvalidState, "The maintenance plan is not active.");
        if (entitlement.Status is not (EntitlementStatuses.Available or EntitlementStatuses.NotCompleted))
            return Fail(AfterSalesErrorCodes.InvalidState, $"This visit is {entitlement.Status}.");
        var start = preferredStartsAt.ToUniversalTime();
        var check = await BookingProblemAsync(entitlement, term, start, cancellationToken);
        if (check is not null) return check;
        var installation = (await data.GetInstallationAsync(term.ProjectId.Value, cancellationToken))!;

        var now = time.GetUtcNow();
        var request = new ServiceRequest
        {
            Id = Guid.NewGuid(), RequestNumber = AfterSalesWorkflow.NewRequestNumber(now), Kind = ServiceRequestKinds.Maintenance, Status = ServiceRequestStatuses.Submitted,
            CustomerUserId = customerUserId, ProjectId = installation.ProjectId, PropertySiteId = installation.PropertySiteId,
            Description = Text.Trim(note, 2000) ?? $"Maintenance visit (plan month {entitlement.PlanMonth})", PreferredStartsAt = start,
            MaintenanceEntitlementId = entitlementId, CreatedAt = now, UpdatedAt = now,
        };
        bool booked;
        try
        {
            booked = await data.ExecuteInTransactionAsync<bool>(async token =>
            {
                var tracked = (await data.FindEntitlementAsync(entitlementId, true, token))!;
                if (tracked.Status is not (EntitlementStatuses.Available or EntitlementStatuses.NotCompleted)) return (false, false);
                data.Add(request);
                tracked.Status = EntitlementStatuses.Booked;
                tracked.CurrentRequestId = request.Id;
                tracked.UpdatedAt = now;
                tracked.Revision++;
                // A booking answers the Sales follow-up of this visit.
                if (await data.FindOpenTaskAsync(null, entitlementId, SalesTaskTypes.MaintenanceFollowUp, true, token) is { } followUp)
                {
                    followUp.Status = SalesTaskStatuses.Done;
                    followUp.Outcome = FollowUpOutcomes.Booked;
                    followUp.CompletedAt = now;
                    followUp.UpdatedAt = now;
                    followUp.Revision++;
                }
                AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "MAINTENANCE_BOOKED", customerUserId, $"plan month {tracked.PlanMonth}, preferred {start:O}", now);
                AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Admin, token), "MAINTENANCE_BOOKED",
                    $"Maintenance booking {request.RequestNumber} needs a technician.", now, request.Id);
                await data.SaveChangesAsync(token);
                return (true, true);
            }, cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            booked = false;   // the unique "one live booking per visit" index or the entitlement revision caught a parallel booking
        }
        if (!booked) return Fail(AfterSalesErrorCodes.InvalidState, "This visit was booked meanwhile.");
        return OperationResult<ServiceRequestView>.Ok(await views.RequestAsync(request, forStaff: false, cancellationToken));
    }

    /// <summary>Changes the preferred time of a maintenance booking (same rules as booking; at least the change lead before a planned visit).</summary>
    public async Task<OperationResult<ServiceRequestView>> RescheduleMaintenanceAsync(Guid customerUserId, Guid requestId, DateTimeOffset preferredStartsAt,
        CancellationToken cancellationToken)
    {
        var request = await OwnedAsync(customerUserId, requestId, cancellationToken);
        if (request is null || request.Kind == ServiceRequestKinds.Fault) return NotFound();
        if (request.Status is not (ServiceRequestStatuses.Submitted or ServiceRequestStatuses.Scheduled or ServiceRequestStatuses.ReadyForWork))
            return Fail(AfterSalesErrorCodes.InvalidState, "This appointment can no longer be changed online.");
        var start = preferredStartsAt.ToUniversalTime();
        var policy = await policies.GetAsync(cancellationToken);
        var now = time.GetUtcNow();
        var scheduled = (await data.ListVisitsAsync(requestId, false, cancellationToken)).FirstOrDefault(v => v.Status == VisitStatuses.Scheduled);
        if (scheduled is not null && scheduled.StartsAt < now.AddHours(policy.Get(AfterSalesSettingKeys.AppointmentChangeLeadHours)))
            return Fail(AfterSalesErrorCodes.ChangeTooLate, $"Appointments can be changed online until {policy.Get(AfterSalesSettingKeys.AppointmentChangeLeadHours)} hours before the start.");
        if (request.MaintenanceEntitlementId is { } entitlementId)
        {
            var entitlement = (await data.FindEntitlementAsync(entitlementId, false, cancellationToken))!;
            var term = (await data.FindSubscriptionAsync(entitlement.SubscriptionId, false, cancellationToken))!;
            if (await BookingProblemAsync(entitlement, term, start, cancellationToken) is { } problem) return problem;
        }
        else if (!AfterSalesRules.RespectsLead(start, now, policy.Get(AfterSalesSettingKeys.MaintenanceBookingLeadDays)))
        {
            return Fail(AfterSalesErrorCodes.BookingTooSoon, $"Book at least {policy.Get(AfterSalesSettingKeys.MaintenanceBookingLeadDays)} days ahead.");
        }
        var result = await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
        {
            var tracked = (await data.FindRequestAsync(requestId, true, token))!;
            await AfterSalesWorkflow.CancelOpenVisitsAsync(data, requestId, "rescheduled by customer", now, token);
            tracked.PreferredStartsAt = start;
            AfterSalesHistory.Record(data, EventSubjects.Request, requestId, "APPOINTMENT_CHANGED", customerUserId, $"new preferred start {start:O}", now);
            // A planned visit is replanned by a Manager for the new time.
            var back = tracked.Kind == ServiceRequestKinds.Maintenance ? ServiceRequestStatuses.Submitted
                : tracked.Status == ServiceRequestStatuses.Scheduled ? ServiceRequestStatuses.ReadyForWork : tracked.Status;
            AfterSalesWorkflow.Move(data, tracked, back, customerUserId, "rescheduled", now);
            await data.SaveChangesAsync(token);
            return (OperationResult<bool>.Ok(true), true);
        }, cancellationToken);
        return result.Succeeded ? await GetAsync(customerUserId, requestId, cancellationToken) : result.As<ServiceRequestView>();
    }

    private async Task<OperationResult<ServiceRequestView>?> BookingProblemAsync(MaintenanceEntitlement entitlement, ServiceSubscription term, DateTimeOffset start,
        CancellationToken token)
    {
        var policy = await policies.GetAsync(token);
        var lead = policy.Get(AfterSalesSettingKeys.MaintenanceBookingLeadDays);
        if (!AfterSalesRules.RespectsLead(start, time.GetUtcNow(), lead)) return Fail(AfterSalesErrorCodes.BookingTooSoon, $"Book at least {lead} days ahead.");
        var latest = entitlement.ExtendedUntil ?? term.EndsAt!.Value;
        if (start < entitlement.PeriodStartsAt || start >= latest)
            return Fail(AfterSalesErrorCodes.OutsidePeriod, $"This visit can be booked from {entitlement.PeriodStartsAt:O} until the plan ends ({latest:O}).");
        return null;
    }

    private async Task FreeEntitlementAsync(ServiceRequest request, DateTimeOffset now, CancellationToken token)
    {
        if (request.MaintenanceEntitlementId is not { } entitlementId) return;
        var entitlement = (await data.FindEntitlementAsync(entitlementId, true, token))!;
        if (entitlement.CurrentRequestId != request.Id) return;
        entitlement.Status = EntitlementStatuses.Available;
        entitlement.CurrentRequestId = null;
        entitlement.UpdatedAt = now;
        entitlement.Revision++;
    }

    // ================================================================== one-time maintenance

    /// <summary>
    /// Asks for a single paid maintenance (no subscription needed; never uses subscription visits).
    /// <para>Default (2026-11-18, <paramref name="inspectionRequired"/> true): technician-priced. The request starts SUBMITTED; a Manager schedules an
    /// INSPECTION visit; the technician records the work items and their diagnosis; the Manager decides coverage per item; the technician prices
    /// the chargeable items from the catalog; the customer accepts and pays (cash or PayOS); a Manager schedules the maintenance visit. No Sales
    /// step is needed.</para>
    /// <para>Legacy (<paramref name="inspectionRequired"/> false): no inspection; Sales prices the job from the shared queue, then the customer pays and a
    /// Manager schedules the visit (unchanged).</para>
    /// </summary>
    public async Task<OperationResult<ServiceRequestView>> RequestOneTimeMaintenanceAsync(Guid customerUserId, Guid projectId, DateTimeOffset preferredStartsAt,
        string? note, CancellationToken cancellationToken, bool inspectionRequired = true)
    {
        var installation = await OwnedHandedOverAsync(customerUserId, projectId, cancellationToken);
        if (!installation.Succeeded) return installation.As<ServiceRequestView>();
        var policy = await policies.GetAsync(cancellationToken);
        var lead = policy.Get(AfterSalesSettingKeys.MaintenanceBookingLeadDays);
        var now = time.GetUtcNow();
        var start = preferredStartsAt.ToUniversalTime();
        if (!AfterSalesRules.RespectsLead(start, now, lead)) return Fail(AfterSalesErrorCodes.BookingTooSoon, $"Book at least {lead} days ahead.");
        var facts = installation.Value!;
        var request = new ServiceRequest
        {
            Id = Guid.NewGuid(), RequestNumber = AfterSalesWorkflow.NewRequestNumber(now), Kind = ServiceRequestKinds.OneTimeMaintenance,
            Status = inspectionRequired ? ServiceRequestStatuses.Submitted : ServiceRequestStatuses.AwaitingQuotation, CustomerUserId = customerUserId,
            ProjectId = facts.ProjectId, PropertySiteId = facts.PropertySiteId,
            Description = Text.Trim(note, 2000) ?? "One-time maintenance", PreferredStartsAt = start, CreatedAt = now, UpdatedAt = now,
        };
        await data.ExecuteInTransactionAsync<bool>(async token =>
        {
            data.Add(request);
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "ONE_TIME_MAINTENANCE_REQUESTED", customerUserId,
                $"preferred {start:O}; {(inspectionRequired ? "inspection and technician pricing" : "Sales pricing without inspection")}", now);
            if (inspectionRequired)
                AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(Identity.Constants.RoleCodes.Admin, token), "INSPECTION_NEEDED",
                    $"{request.RequestNumber}: one-time maintenance requested; schedule an inspection.", now, request.Id);
            else
                await AfterSalesWorkflow.OpenTaskAsync(data, SalesTaskTypes.MaintenanceQuotation, customerUserId, request.Id, null, "Price the one-time maintenance.", now, token);
            await data.SaveChangesAsync(token);
            return (true, true);
        }, cancellationToken);
        return OperationResult<ServiceRequestView>.Ok(await views.RequestAsync(request, forStaff: false, cancellationToken));
    }

    public async Task<IReadOnlyList<NotificationView>> NotificationsAsync(Guid userId, CancellationToken cancellationToken)
        => (await data.ListNotificationsAsync(userId, cancellationToken)).Select(views.Notification).ToList();

    /// <summary>One page of the caller's notifications (SQL paging; newest first). Unlike the legacy list it is not capped at 100: every page is reachable.</summary>
    public async Task<Common.Paging.PagedResult<NotificationView>> PageNotificationsAsync(Guid userId, Common.Paging.PageRequest page, CancellationToken cancellationToken)
    {
        var (rows, total) = await data.PageNotificationsAsync(userId, page.Skip, page.PageSize, cancellationToken);
        return page.Result(rows.Select(views.Notification).ToList(), total);
    }

    /// <summary>One page of the customer's own requests (SQL paging; newest first). Only the caller's rows are counted and returned.</summary>
    public async Task<Common.Paging.PagedResult<ServiceRequestSummary>> PageAsync(Guid customerUserId, Common.Paging.PageRequest page, CancellationToken cancellationToken)
    {
        var (rows, total) = await data.PageRequestsAsync(new RequestFilter(CustomerUserId: customerUserId), page.Skip, page.PageSize, cancellationToken);
        return page.Result(rows.Select(views.Summary).ToList(), total);
    }

    /// <summary>
    /// Marks an owned notification as read: read_at is persisted, so every device derives the same unread state. Idempotent (a second
    /// call keeps the first read time). Another user's notification is "not found", never "forbidden" (no existence leak).
    /// </summary>
    public async Task<OperationResult<NotificationView>> MarkNotificationReadAsync(Guid userId, Guid notificationId, CancellationToken cancellationToken)
        => await data.ExecuteInTransactionAsync<OperationResult<NotificationView>>(async token =>
        {
            var notification = await data.FindNotificationAsync(notificationId, userId, true, token);
            if (notification is null)
                return (OperationResult<NotificationView>.Fail(AfterSalesErrorCodes.NotificationNotFound, "The notification was not found."), false);
            if (notification.ReadAt is null)
            {
                notification.ReadAt = time.GetUtcNow();
                await data.SaveChangesAsync(token);
            }
            return (OperationResult<NotificationView>.Ok(views.Notification(notification)), true);
        }, cancellationToken);

    // ================================================================== helpers

    private async Task<ServiceRequest?> OwnedAsync(Guid customerUserId, Guid requestId, CancellationToken token)
        => await data.FindRequestAsync(requestId, false, token) is { } request && request.CustomerUserId == customerUserId ? request : null;

    private async Task<OperationResult<InstallationFacts>> OwnedHandedOverAsync(Guid customerUserId, Guid projectId, CancellationToken token)
    {
        var installation = await data.GetInstallationAsync(projectId, token);
        if (installation is null || installation.CustomerUserId != customerUserId)
            return OperationResult<InstallationFacts>.Fail(AfterSalesErrorCodes.ProjectNotFound, "Installation was not found.");
        // Problems before handover belong to the installation completion workflow (rework), not to after-sales.
        if (installation.ProjectStatus != InstallationStatuses.Completed || installation.HandoverAt is null)
            return OperationResult<InstallationFacts>.Fail(AfterSalesErrorCodes.NotHandedOver, "After-sales services start after the installation is handed over.");
        return OperationResult<InstallationFacts>.Ok(installation);
    }

    /// <summary>Customer photos must be verified SERVICE_EVIDENCE files they uploaded, each used once.</summary>
    private async Task<OperationResult<IReadOnlyList<Guid>>> VerifiedEvidenceAsync(Guid uploaderUserId, IReadOnlyList<Guid> fileIds, CancellationToken token)
    {
        if (fileIds.Count == 0) return OperationResult<IReadOnlyList<Guid>>.Ok([]);
        if (fileIds.Count > 10) return OperationResult<IReadOnlyList<Guid>>.Fail(AfterSalesErrorCodes.ValidationFailed, "At most 10 photos at once.");
        var verified = await files.RequireVerifiedAsync(fileIds, FilePurposes.ServiceEvidence, uploaderUserId, token);
        if (!verified.Succeeded) return verified.As<IReadOnlyList<Guid>>();
        foreach (var id in fileIds)
            if (await data.IsEvidenceFileUsedAsync(id, token))
                return OperationResult<IReadOnlyList<Guid>>.Fail(AfterSalesErrorCodes.ValidationFailed, "A photo can be attached only once.");
        return OperationResult<IReadOnlyList<Guid>>.Ok(fileIds.Distinct().ToList());
    }

    private static OperationResult<bool> Bad(string message) => OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, message);
    private static OperationResult<ServiceRequestView> Fail(string code, string message) => OperationResult<ServiceRequestView>.Fail(code, message);
    private static OperationResult<ServiceRequestView> NotFound() => Fail(AfterSalesErrorCodes.RequestNotFound, "Request was not found.");
    private static OperationResult<ServiceRequestView> Invalid(string field, string message)
        => OperationResult<ServiceRequestView>.Fail(AfterSalesErrorCodes.ValidationFailed, "One or more fields are invalid.", new Dictionary<string, string[]> { [field] = [message] });
}
