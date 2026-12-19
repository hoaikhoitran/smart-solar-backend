using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Warranty;

namespace SmartSolar.Modules.AfterSales;

/// <summary>
/// Applies one coverage to one diagnosed item: the single place of the coverage rules (installation / repair warranty windows, verified manufacturer
/// warranty, the single-panel warranty extension in force at the report, the disaster term of an approved claim, the server-computed partial remedy and the
/// repair-workmanship snapshot). Used by the automatic entitlement decision (2026-12-14, actor null = the backend) and by the Manager's decision of legacy
/// records. Runs inside the caller's transaction; never commits.
/// </summary>
public static class CoverageApplication
{
    public static async Task<OperationResult<bool>?> ApplyAsync(IAfterSalesUnitOfWork data, WarrantyDiagnosisService? diagnosis, ServiceRequest request, ServiceItem item,
        CoverageDecision decision, DisasterClaim? claim, Guid? actorUserId, DateTimeOffset now, CancellationToken token)
    {
        // 2026-12-18: disaster protection supports repair costs only; a new replacement device is never subsidized (any decision path, legacy included).
        if (decision.Coverage == ItemCoverages.DisasterProtection
            && (decision.RepairMethod?.Trim().ToUpperInvariant() ?? item.RepairMethod) == RepairMethods.Replacement)
            return OperationResult<bool>.Fail(AfterSalesErrorCodes.DisasterReplacementExcluded,
                $"Item {item.Id}: {DisasterProtectionTerms.ReplacementExclusionReason}");
        var problem = decision.Coverage switch
        {
            ItemCoverages.InstallationWarranty when request.InstallationWarrantyEndsAt is null
                => "No installation warranty duration is recorded for this contract (signed before warranty options existed); decide the item as chargeable or follow the legacy-contract policy.",
            ItemCoverages.InstallationWarranty when !request.WithinInstallationWarranty => "The installation warranty had ended when the fault was reported.",
            ItemCoverages.RepairWarranty when !request.WithinRepairWarranty => "No paid-repair warranty covered this installation when the fault was reported.",
            ItemCoverages.DisasterProtection when claim?.Status != ClaimStatuses.Approved => "The disaster-protection claim is not eligible (evaluated automatically).",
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
            // The technician's proposed method is accepted with the decision (null approver = decided by the backend from the technician's facts).
            item.RepairMethodApprovedByUserId = actorUserId;
            item.RepairMethodApprovedAt = now;
        }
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
        if (decision.Coverage == ItemCoverages.WarrantyExtension && !await ExtensionCoversAsync(data, request, asset, token))
            return Bad(asset is null || asset.AssetType != AssetTypes.Panel || asset.ProjectId != request.ProjectId
                ? "The item must reference a panel of this installation."
                : "No warranty extension covered this fault.");
        // Disaster protection (2026-12-10): an approved claim covers only equipment its own term protects (never unrelated or uncovered items).
        if (decision.Coverage == ItemCoverages.DisasterProtection && await DisasterCoverageProblemAsync(data, request, claim!, asset, token) is { } disasterProblem)
            return Bad(disasterProblem);
        item.CoverageDecidedByUserId = actorUserId;
        item.CoverageDecidedAt = now;
        // A covered (free) V3 repair commits its repair warranty now from the active repair policy; without one, none is committed (recorded).
        if (diagnosis is not null && item.DiagnosisState is not null && !ItemCoverages.NeedsQuotation(decision.Coverage) && decision.Coverage != ItemCoverages.Pending
            && await diagnosis.SnapshotRepairPolicyAsync(request, item, now, token) is { } noRepairPolicy)
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "REPAIR_POLICY_MISSING", actorUserId,
                $"item {item.Id}: {noRepairPolicy.Message} No repair warranty is committed for this covered repair.", now);
        // Snapshot of the equipment-warranty facts the decision was made with (later catalog or asset changes do not rewrite it).
        item.EquipmentWarrantyMonths = asset?.WarrantyMonths;
        item.EquipmentWarrantySource = asset?.WarrantySource;
        item.EquipmentWarrantyEndsAt = asset?.WarrantyEndsAt;
        item.Coverage = decision.Coverage;
        item.CoverageReason = Text.Trim(decision.Reason, 1000);
        if (!ItemCoverages.NeedsQuotation(item)) item.Status = ItemStatuses.Authorized;
        item.UpdatedAt = now;
        // The decision names the category it used; the item's equipment (manufacturer) warranty is recorded as a separate fact, so an
        // ended installation warranty is never mistaken for an ended equipment warranty.
        var equipment = asset is null ? "no installed asset linked"
            : asset.WarrantyMonths is { } months
                ? asset.WarrantyEndsAt is { } ends
                    ? $"equipment warranty {months} months ({asset.WarrantySource ?? "unknown source"}), {asset.WarrantyStartsAt:yyyy-MM-dd} → {ends:yyyy-MM-dd} UTC"
                    : $"equipment warranty {months} months ({asset.WarrantySource ?? "unknown source"}), start not determined, asset registered {asset.RegisteredAt:yyyy-MM-dd} UTC"
                : "equipment warranty unknown (no catalog warranty)";
        AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "COVERAGE_DECIDED", actorUserId,
            $"item {item.Id}: {item.Coverage}{(item.ChargeableRemedies is { } payable ? $" (partial: payable {payable})" : "")}"
            + $"{(actorUserId is null ? " (automatic entitlement evaluation)" : "")}; {item.CoverageReason}; considered: {equipment}", now);
        return null;
    }

    /// <summary>A paid single-panel warranty-extension term of this customer and installation held the panel at the report time.</summary>
    private static async Task<bool> ExtensionCoversAsync(IAfterSalesUnitOfWork data, ServiceRequest request, Installations.InstalledAsset? asset, CancellationToken token)
    {
        if (asset is null || asset.AssetType != AssetTypes.Panel || asset.ProjectId != request.ProjectId) return false;
        foreach (var allocation in await data.ListCoverageAllocationsForAssetAsync(asset.Id, false, token))
        {
            if (allocation.Kind != ServicePackageKinds.WarrantyExtension || allocation.UnitCount != 1) continue;
            if (await data.FindSubscriptionAsync(allocation.SubscriptionId, false, token) is { Kind: ServicePackageKinds.WarrantyExtension } s
                && s.CustomerUserId == request.CustomerUserId && s.ProjectId == request.ProjectId && s.CoverageScope == CoverageScopes.Panel
                && s.PaidAt is { } paidAt && paidAt <= request.CreatedAt
                && s.Status is SubscriptionStatuses.Active or SubscriptionStatuses.Expired or SubscriptionStatuses.Paid
                && s.StartsAt is { } startsAt && s.EndsAt is { } endsAt && startsAt <= request.CreatedAt && endsAt > request.CreatedAt)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Why an item cannot be covered by the request's approved disaster claim: the term must be this customer's paid term of this installation, in force at
    /// the incident for the claimed disaster type (waiting period included), and the item's equipment must be of this installation; a PANEL-scope term
    /// (full-contract or legacy partial) covers only the panel rows allocated to it. Null = coverable.
    /// </summary>
    public static async Task<string?> DisasterCoverageProblemAsync(IAfterSalesUnitOfWork data, ServiceRequest request, DisasterClaim claim,
        Installations.InstalledAsset? asset, CancellationToken token)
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

    private static OperationResult<bool> Bad(string message) => OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, message);
}

/// <summary>Result of the automatic entitlement evaluation of one item (also returned to the technician and shown to staff).</summary>
/// <param name="Outcome"><see cref="EntitlementOutcomes"/>.</param>
/// <param name="Coverage">The coverage decided (DECIDED only).</param>
/// <param name="Reasons">Machine-readable reason codes of the evaluation (eligibility engine).</param>
/// <param name="MissingInformation">What the technician must still supply (INSUFFICIENT_INFORMATION).</param>
public sealed record ItemEntitlementOutcome(Guid ItemId, string Outcome, string? Coverage, string Explanation, IReadOnlyList<string> Reasons,
    IReadOnlyList<string> MissingInformation);

/// <summary>Outcomes of the automatic entitlement evaluation of a diagnosed item.</summary>
public static class EntitlementOutcomes
{
    /// <summary>Covered free (or chargeable because no warranty applies, with reasons): the item continues without any Manager approval.</summary>
    public const string Decided = "DECIDED";
    /// <summary>Policy facts, evidence, the repair method or a verified warranty start are missing: the technician supplements them. Never charged meanwhile.</summary>
    public const string InsufficientInformation = "INSUFFICIENT_INFORMATION";
    /// <summary>The fault is not classified with a registered code (unresolved / correction requested).</summary>
    public const string DiagnosisUnresolved = "DIAGNOSIS_UNRESOLVED";
    /// <summary>History only (not produced since 2026-12-14: disaster claims are evaluated automatically; missing evidence is INSUFFICIENT_INFORMATION).</summary>
    public const string AwaitingClaimDecision = "AWAITING_CLAIM_DECISION";
    /// <summary>A historical contract without any warranty schedule (structured or unstructured item): decided by a Manager under the legacy rules with a recorded reason. Never a new contract.</summary>
    public const string LegacyDecisionRequired = "LEGACY_DECISION_REQUIRED";
    public static readonly IReadOnlyList<string> All = [Decided, InsufficientInformation, DiagnosisUnresolved, AwaitingClaimDecision, LegacyDecisionRequired];
}

/// <summary>
/// Automatic warranty entitlement (2026-12-14): the technician submits the diagnosis (affected equipment, fault code, proposed method, visit evidence); the backend
/// decides the coverage of every open, undecided structured item from the frozen contractual snapshots through the existing evaluation engine and
/// <see cref="CoverageApplication"/> — no Manager approval. Order: a free warranty that is ELIGIBLE (manufacturer, warranty extension, installation and repair
/// workmanship, in the engine's order), then disaster protection of an approved claim; NOT_ELIGIBLE everywhere (with reasons) is CHARGEABLE; anything else
/// (genuinely missing data — evidence, method, warranty start —, a pending claim, a legacy record) stays undecided and is never charged.
/// </summary>
public static class AutomaticCoverage
{
    private static readonly string[] FreeCoverages =
        [ItemCoverages.ManufacturerWarranty, ItemCoverages.WarrantyExtension, ItemCoverages.InstallationWarranty, ItemCoverages.RepairWarranty];

    /// <summary>Evaluates and decides every open, undecided item of the request (inside the caller's transaction).</summary>
    public static async Task<IReadOnlyList<ItemEntitlementOutcome>> DecideAsync(IAfterSalesUnitOfWork data, WarrantyDiagnosisService diagnosis, ServiceRequest request,
        IReadOnlyList<ServiceItem> items, DateTimeOffset now, CancellationToken token)
    {
        var outcomes = new List<ItemEntitlementOutcome>();
        var claim = await data.FindClaimForRequestAsync(request.Id, true, token);
        // 2026-12-14: a pending disaster claim is evaluated by the contractual rules first (no Manager approval), so its items are decided on its result.
        if (claim is not null) await DisasterClaimEvaluation.ApplyAsync(data, request, claim, null, now, token);
        foreach (var item in items.Where(i => i.Status == ItemStatuses.Open && i.Coverage == ItemCoverages.Pending))
            outcomes.Add(await DecideItemAsync(data, diagnosis, request, item, claim, now, token));
        return outcomes;
    }

    private static async Task<ItemEntitlementOutcome> DecideItemAsync(IAfterSalesUnitOfWork data, WarrantyDiagnosisService diagnosis, ServiceRequest request,
        ServiceItem item, DisasterClaim? claim, DateTimeOffset now, CancellationToken token)
    {
        ItemEntitlementOutcome Outcome(string outcome, string explanation, IReadOnlyList<string>? reasons = null, IReadOnlyList<string>? missing = null, string? coverage = null)
        {
            if (outcome != EntitlementOutcomes.Decided)
            {
                // A coverage tried and refused may have touched the item: an undecided item keeps no approval and no payable part.
                item.RepairMethodApprovedByUserId = null;
                item.RepairMethodApprovedAt = null;
                item.ChargeableRemedies = null;
                item.RepairWarrantySourceItemId = null;
            }
            return new(item.Id, outcome, coverage, explanation, reasons ?? [], missing ?? []);
        }

        if (item.DiagnosisState is null)
        {
            if (await diagnosis.IsHistoricalContractAsync(request, token))
                return Outcome(EntitlementOutcomes.LegacyDecisionRequired, "Item recorded before structured diagnosis on a historical contract: decided by a Manager under the legacy rules.");
            // A contract with a warranty schedule never takes the legacy path: the item must be classified with a registered fault code (the existing
            // correction state, visible to every view; the technician re-diagnoses it with PUT …/items/{itemId}/diagnosis).
            item.DiagnosisState = DiagnosisStates.CorrectionRequired;
            item.DiagnosisReviewNote = "Phân loại lại hạng mục bằng mã lỗi đã đăng ký (hợp đồng có lịch bảo hành; không áp dụng quyết định theo quy tắc cũ).";
            item.UpdatedAt = now;
            return Outcome(EntitlementOutcomes.DiagnosisUnresolved, "Item recorded before structured diagnosis: classify it with a registered fault code (the contract has a warranty schedule).");
        }
        if (DiagnosisStates.BlocksDecision(item.DiagnosisState) || item.FaultId is null)
            return Outcome(EntitlementOutcomes.DiagnosisUnresolved, $"The diagnosis is {item.DiagnosisState}: classify it with a registered fault code.");
        var evaluation = await diagnosis.EvaluateItemAsync(request, item, token);
        if (evaluation is null) return Outcome(EntitlementOutcomes.DiagnosisUnresolved, "The item's fault code is missing.");
        WarrantyDiagnosisService.Store(item, evaluation);
        var reasons = evaluation.Candidates.SelectMany(c => c.ReasonCodes).Distinct().ToList();
        if (item.RepairMethod is null || !RepairMethods.All.Contains(item.RepairMethod))
            return Outcome(EntitlementOutcomes.InsufficientInformation, "Propose the repair method (ON_SITE, OFF_SITE or REPLACEMENT).", reasons,
                ["repairMethod"]);

        // 1. A free warranty that the contractual evaluation finds ELIGIBLE (in the engine's order), applied through the shared rules.
        var problems = new List<string>();
        foreach (var candidate in evaluation.Candidates.Where(c => c.Result == EligibilityResults.Eligible))
        {
            var coverage = FreeCoverages.FirstOrDefault(c => WarrantyDiagnosisService.WarrantyTypeOf(c) == candidate.WarrantyType);
            if (coverage is null) continue;
            var applied = await CoverageApplication.ApplyAsync(data, diagnosis, request, item, new CoverageDecision(item.Id, coverage, candidate.Explanation, item.RepairMethod),
                claim, null, now, token);
            if (applied is null) return Outcome(EntitlementOutcomes.Decided, candidate.Explanation, candidate.ReasonCodes, coverage: coverage);
            problems.Add($"{coverage}: {applied.Message}");
        }
        var free = evaluation.Candidates.Where(c => c.Result == EligibilityResults.Eligible && c.WarrantyType != EvaluatedWarrantyTypes.DisasterProtection).ToList();
        if (free.Count > 0)
            // Covered but not applicable as proposed (e.g. the method's remedies are outside the policy, a free REPLACEMENT that is not replacement-eligible,
            // an unverified manufacturer warranty source): the technician corrects the method or facts. Never charged meanwhile.
            return Outcome(EntitlementOutcomes.InsufficientInformation, string.Join(" ", problems), reasons, problems);

        // 2. Disaster protection of a claim the backend found eligible; a claim still missing the visit evidence of the damage waits for it.
        // 2026-12-18: disaster protection supports REPAIR costs only — a REPLACEMENT (new device) is never subsidized, so the claim plays no part in its
        // decision: it is decided on the remaining facts (a replacement the customer pays for is then sold through the REPLACEMENT_PURCHASE workflow).
        var replacement = item.RepairMethod == RepairMethods.Replacement;
        var disaster = replacement ? null : evaluation.Candidates.FirstOrDefault(c => c.WarrantyType == EvaluatedWarrantyTypes.DisasterProtection);
        if (disaster?.Result == EligibilityResults.Eligible)
        {
            var applied = await CoverageApplication.ApplyAsync(data, diagnosis, request, item,
                new CoverageDecision(item.Id, ItemCoverages.DisasterProtection, disaster.Explanation, item.RepairMethod), claim, null, now, token);
            return applied is null
                ? Outcome(EntitlementOutcomes.Decided, disaster.Explanation, disaster.ReasonCodes, coverage: ItemCoverages.DisasterProtection)
                : Outcome(EntitlementOutcomes.InsufficientInformation, applied.Message!, reasons, [applied.Message!]);
        }
        if (disaster?.ReasonCodes.Contains(EligibilityReasons.DisasterClaimPending) == true)
            return Outcome(EntitlementOutcomes.InsufficientInformation, disaster.Explanation, reasons, disaster.MissingConditions.Select(m => $"{disaster.WarrantyType}: {m}").ToList());

        // 3. Data genuinely missing (warranty start, required evidence, an unlinked device…): supplied, then re-evaluated (never charged meanwhile).
        var review = evaluation.Candidates.Where(c => c.Result == EligibilityResults.RequiresReview
                                                     && !(replacement && c.WarrantyType == EvaluatedWarrantyTypes.DisasterProtection)).ToList();
        var factual = review.Where(c => !WarrantyDiagnosisService.IsLegacyOnly(c)).ToList();
        if (factual.Count > 0)
            return Outcome(EntitlementOutcomes.InsufficientInformation, string.Join(" ", factual.Select(c => c.Explanation)), reasons,
                factual.SelectMany(c => c.MissingConditions.Select(m => $"{c.WarrantyType}: {m}")).ToList());
        if (review.Count > 0)
            // Strictly historical contracts (no warranty schedule at all) fall back to the Manager's legacy decision; a new contract never does.
            return evaluation.IsHistoricalContract
                ? Outcome(EntitlementOutcomes.LegacyDecisionRequired,
                    "Historical contract without a warranty schedule: a Manager decides it under the legacy rules with a recorded reason.", reasons)
                : Outcome(EntitlementOutcomes.InsufficientInformation, WarrantyDiagnosisService.UnlinkedDevice, reasons, [WarrantyDiagnosisService.UnlinkedDevice]);

        // 4. Not eligible for any warranty (explicit reasons): chargeable, quoted and agreed before any work — or, for a REPLACEMENT, bought through the
        // REPLACEMENT_PURCHASE workflow (never quoted in the after-sales request).
        var why = evaluation.Candidates.Count == 0 ? evaluation.Explanation : string.Join(" ", evaluation.Candidates
            .Where(c => !(replacement && c.WarrantyType == EvaluatedWarrantyTypes.DisasterProtection)).Select(c => $"{c.WarrantyType}: {c.Explanation}"));
        if (replacement && evaluation.Candidates.Any(c => c.WarrantyType == EvaluatedWarrantyTypes.DisasterProtection))
            why = Text.Trim($"{why} {DisasterProtectionTerms.ReplacementExclusionReason}", 1000)!;
        var chargeable = await CoverageApplication.ApplyAsync(data, diagnosis, request, item, new CoverageDecision(item.Id, ItemCoverages.Chargeable, why, item.RepairMethod),
            claim, null, now, token);
        return chargeable is null
            ? Outcome(EntitlementOutcomes.Decided, why, reasons.Count == 0 ? evaluation.ReasonCodes : reasons, coverage: ItemCoverages.Chargeable)
            : Outcome(EntitlementOutcomes.InsufficientInformation, chargeable.Message!, reasons, [chargeable.Message!]);
    }

    /// <summary>
    /// After an automatic evaluation: moves the request (not while work is on site), opens the quotation task for chargeable items, and notifies — the customer
    /// when something was decided, the technician when information is missing, the Managers only for a legacy decision.
    /// </summary>
    public static async Task FinishAsync(IAfterSalesUnitOfWork data, ServiceRequest request, IReadOnlyList<ServiceItem> items, IReadOnlyList<ItemEntitlementOutcome> outcomes,
        Guid? actorUserId, DateTimeOffset now, CancellationToken token)
    {
        if (outcomes.Count == 0) return;
        request.Revision++;
        request.UpdatedAt = now;
        if (request.Status is not (ServiceRequestStatuses.InProgress or ServiceRequestStatuses.Scheduled))
            AfterSalesWorkflow.Move(data, request, AfterSalesWorkflow.NextStatus(items), actorUserId, "automatic warranty entitlement evaluation", now);
        if (items.Any(ItemCoverages.AwaitsQuotation))
            await AfterSalesWorkflow.OpenTaskAsync(data, SalesTaskTypes.RepairQuotation, request.CustomerUserId, request.Id, "Prepare the repair quotation.", now, token);
        foreach (var o in outcomes)
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "ENTITLEMENT_EVALUATED", actorUserId,
                $"item {o.ItemId}: {o.Outcome}{(o.Coverage is { } c ? $" {c}" : "")}; {string.Join(", ", o.Reasons)}"
                + (o.MissingInformation.Count > 0 ? $"; missing: {string.Join("; ", o.MissingInformation)}" : ""), now);
        if (outcomes.Any(o => o.Outcome == EntitlementOutcomes.Decided))
            AfterSalesHistory.Notify(data, request.CustomerUserId, "COVERAGE_DECIDED",
                $"{request.RequestNumber}: kết quả kiểm tra đã được đánh giá bảo hành tự động theo hợp đồng.", now, request.Id);
        foreach (var reporter in outcomes.Where(o => o.Outcome is EntitlementOutcomes.InsufficientInformation or EntitlementOutcomes.DiagnosisUnresolved)
                     .Select(o => items.First(i => i.Id == o.ItemId).ReportedByUserId).Distinct())
            AfterSalesHistory.Notify(data, reporter, "WARRANTY_INFORMATION_REQUIRED",
                $"{request.RequestNumber}: cần bổ sung thông tin còn thiếu (bằng chứng, phương án sửa chữa hoặc ngày bắt đầu bảo hành) để xác định bảo hành.", now, request.Id);
        if (outcomes.Any(o => o.Outcome == EntitlementOutcomes.LegacyDecisionRequired))
            AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Manager, token), "LEGACY_COVERAGE_DECISION_REQUIRED",
                $"{request.RequestNumber}: an item of a legacy contract (no warranty snapshot) needs a coverage decision under the legacy rules.", now, request.Id);
    }

    /// <summary>Evaluates, decides and finishes in one call (the common path of every trigger).</summary>
    public static async Task<IReadOnlyList<ItemEntitlementOutcome>> RunAsync(IAfterSalesUnitOfWork data, WarrantyDiagnosisService? diagnosis, ServiceRequest request,
        Guid? actorUserId, DateTimeOffset now, CancellationToken token)
    {
        if (diagnosis is null) return [];
        await data.SaveChangesAsync(token);   // new items and facts of this transaction are read back by the evaluation
        var items = await data.ListItemsAsync(request.Id, true, token);
        var outcomes = await DecideAsync(data, diagnosis, request, items, now, token);
        await FinishAsync(data, request, items, outcomes, actorUserId, now, token);
        return outcomes;
    }
}

/// <summary>
/// Automatic disaster-protection claim evaluation (2026-12-14): no Manager approval or rejection. A pending claim (SUBMITTED, or a historical
/// RECONSIDERATION_REQUESTED) is evaluated by the existing contractual rules — this customer's paid term recorded at submission, in force at the incident,
/// the disaster type covered, the waiting period passed, submitted before the term ended — and needs the technician's visit evidence of the damage.
/// APPROVED (no decider) or NOT_ELIGIBLE with the rule's reason; without visit evidence it stays pending. Equipment allocation, support limits and
/// reservation / consumption are applied per item by the existing rules (<see cref="CoverageApplication"/>, quotation issue, acceptance). A decided claim
/// (APPROVED / REJECTED / NOT_ELIGIBLE, historical Manager decisions included) is never changed.
/// </summary>
public static class DisasterClaimEvaluation
{
    public static bool IsPending(DisasterClaim claim) => claim.Status is ClaimStatuses.Submitted or ClaimStatuses.ReconsiderationRequested;

    /// <summary>The status the claim has under the rules now (APPROVED / NOT_ELIGIBLE), or null while the visit evidence is missing; a decided claim keeps its own.</summary>
    public static async Task<(string? Status, string? Reason)> ResultAsync(IAfterSalesUnitOfWork data, ServiceRequest request, DisasterClaim claim, bool? hasVisitEvidence,
        CancellationToken token)
    {
        if (!IsPending(claim)) return (claim.Status, claim.DecisionReason);
        var term = claim.SubscriptionId is { } termId ? await data.FindSubscriptionAsync(termId, false, token) : null;
        var problem = term is null || term.Kind != ServicePackageKinds.DisasterProtection || term.CustomerUserId != request.CustomerUserId
            ? "No disaster-protection term of this customer covered the incident."
            : term.StartsAt is null || term.Status is not (SubscriptionStatuses.Active or SubscriptionStatuses.Expired)
                ? "The disaster-protection term is not a paid term that has started."
                : AfterSalesRules.DisasterIneligibility(term, claim.DisasterType, claim.IncidentOccurredAt, request.CreatedAt);
        if (problem is not null) return (ClaimStatuses.NotEligible, problem);
        var evidence = hasVisitEvidence ?? (await data.ListEvidenceAsync(request.Id, token)).Any(e => e.VisitId is not null);
        if (!evidence) return (null, "visit evidence (photos) of the damage");
        return (ClaimStatuses.Approved,
            $"Eligible automatically: {term!.PackageName} term in force at the incident, {claim.DisasterType} covered, waiting period passed.");
    }

    /// <summary>Evaluates a pending, tracked claim and stores the result (actor null = the backend), with history and the customer's notification.</summary>
    public static async Task ApplyAsync(IAfterSalesUnitOfWork data, ServiceRequest request, DisasterClaim claim, bool? hasVisitEvidence, DateTimeOffset now,
        CancellationToken token)
    {
        if (!IsPending(claim)) return;
        var (status, reason) = await ResultAsync(data, request, claim, hasVisitEvidence, token);
        if (status is null) return;
        if (claim.Status == ClaimStatuses.ReconsiderationRequested) claim.FirstDecisionReason ??= claim.DecisionReason;
        claim.Status = status;
        claim.DecisionReason = reason;
        claim.DecidedByUserId = null;
        claim.DecidedAt = now;
        claim.UpdatedAt = now;
        claim.Revision++;
        var eventType = status == ClaimStatuses.Approved ? "CLAIM_ELIGIBLE" : "CLAIM_NOT_ELIGIBLE";
        AfterSalesHistory.Record(data, EventSubjects.Claim, claim.Id, eventType, null, reason, now);
        AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, eventType, null, reason, now);
        AfterSalesHistory.Notify(data, request.CustomerUserId, "CLAIM_DECIDED", status == ClaimStatuses.Approved
            ? $"{request.RequestNumber}: yêu cầu bảo vệ thiên tai đủ điều kiện theo gói đã mua; phần hỗ trợ được áp dụng vào chi phí sửa chữa (không áp dụng cho chi phí mua thiết bị mới để thay thế)."
            : $"{request.RequestNumber}: yêu cầu bảo vệ thiên tai không đủ điều kiện: {reason}", now, request.Id);
    }
}

/// <summary>Free-replacement path of a device whose off-site repair failed (<see cref="OffSiteEntitlement"/>).</summary>
public static class ReplacementPaths
{
    /// <summary>Entitled: the backend set the WARRANTY funding; a Manager registers the physical replacement device, then the customer books its installation.</summary>
    public const string FreeReplacement = "FREE_REPLACEMENT";
    /// <summary>Not entitled (finalized, with reasons): unrepaired return, or the customer buys new equipment through Flow 2 at the return visit.</summary>
    public const string NotEligible = "NOT_ELIGIBLE";
    /// <summary>Facts or evidence are missing: the technician supplies them; nothing is granted or charged meanwhile.</summary>
    public const string InformationRequired = "INFORMATION_REQUIRED";
    /// <summary>Already resolved earlier (funding set, return authorized, replacement registered or a paid replacement exists): unchanged.</summary>
    public const string AlreadyResolved = "ALREADY_RESOLVED";
}

/// <summary>
/// Free-replacement entitlement of an off-site device (2026-12-14). The entitlement is evaluated on the device's frozen contractual snapshot at the INCIDENT
/// (report) date — stored on the item at diagnosis and again at pickup — and finalized when the failed repair is recorded: ELIGIBLE sets the WARRANTY funding
/// (no Manager approval; the factory's completion date never moves the entitlement date), NOT_ELIGIBLE is final (a failed repair never grants it, and a
/// Manager cannot override it by recording the failure), REQUIRES_REVIEW waits for genuinely missing data (warranty start, visit evidence) and is resolved
/// by a re-evaluation once it exists. Never charges anything.
/// </summary>
public static class OffSiteEntitlement
{
    /// <summary>True once the failed repair fixed the entitlement (funding set, or ELIGIBLE / NOT_ELIGIBLE stored when NOT_REPAIRED was recorded).</summary>
    public static bool IsFinal(EquipmentPickupItem pickup, ServiceItem item)
        => pickup.RepairOutcome is OffSiteRepairOutcomes.NotRepaired or OffSiteRepairOutcomes.ReplacedByManufacturer
           && (pickup.ReplacementFunding is not null || item.ReplacementEligibilityResult is EligibilityResults.Eligible or EligibilityResults.NotEligible);

    /// <summary>The current off-site pickup rows of a service item (newest first).</summary>
    public static async Task<IReadOnlyList<EquipmentPickupItem>> PickupsOfAsync(IAfterSalesUnitOfWork data, ServiceItem item, bool track, CancellationToken token)
    {
        var receipts = await data.ListPickupReceiptsAsync(item.RequestId, false, token);
        return (await data.ListPickupItemsAsync(receipts.Select(r => r.Id).ToList(), track, token))
            .Where(p => p.ServiceItemId == item.Id && p.Status != PickupItemStatuses.Cancelled).OrderByDescending(p => p.UpdatedAt).ToList();
    }

    /// <summary>
    /// Resolves the replacement path of a failed off-site repair (inside the caller's transaction): evaluates the item's entitlement on its own contractual
    /// terms, stores it, sets the WARRANTY funding when ELIGIBLE and notifies the customer, the Managers (physical device) or the technician (missing data).
    /// </summary>
    public static async Task<string> ResolveFailedRepairAsync(IAfterSalesUnitOfWork data, WarrantyDiagnosisService? diagnosis, ServiceRequest request, ServiceItem item,
        EquipmentPickupItem pickup, Guid? actorUserId, DateTimeOffset now, CancellationToken token)
    {
        if (pickup.RepairOutcome != OffSiteRepairOutcomes.NotRepaired || pickup.ReplacementFunding is not null || pickup.ReplacementSerialNumber is not null
            || pickup.UnrepairedReturnAuthorizedAt is not null || pickup.ReplacementServiceItemId is not null)
            return ReplacementPaths.AlreadyResolved;
        var decision = diagnosis is not null
            ? await diagnosis.FreeReplacementAsync(request, item, token)
            : new FreeReplacementDecision(OffSiteLabels.IsWarranty(item.Coverage) && WarrantyDiagnosisService.LegacyRemedyCoversReplacement(item),
                ReplacementBases.LegacyRemedyScope, null);
        var evaluation = decision.Evaluation;
        var detail = $"{pickup.OriginalSerialNumber}: {decision.Basis}; {evaluation?.Result ?? "NOT_EVALUATED"}"
                     + (evaluation is null ? "" : $" ({string.Join(", ", evaluation.ReasonCodes)}); incident {evaluation.IncidentAt:O}");
        item.UpdatedAt = now;
        pickup.UpdatedAt = now;
        if (decision.Entitled)
        {
            pickup.ReplacementFunding = ReplacementFundings.Warranty;
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "FREE_REPLACEMENT_ENTITLED", actorUserId, detail, now);
            AfterSalesHistory.Record(data, EventSubjects.Asset, pickup.AssetId, "FREE_REPLACEMENT_ENTITLED", actorUserId, detail, now);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "FREE_REPLACEMENT_ENTITLED",
                $"{request.RequestNumber}: thiết bị {pickup.OriginalSerialNumber} không sửa được và đủ điều kiện đổi mới miễn phí theo hợp đồng. "
                + "SmartSolar chuẩn bị thiết bị thay thế và sẽ mời bạn đặt lịch lắp đặt.", now, request.Id);
            AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Manager, token), "FREE_REPLACEMENT_DEVICE_REQUIRED",
                $"{request.RequestNumber}: {pickup.OriginalSerialNumber} is entitled to a free replacement ({decision.Basis}); register the replacement device when it is at SmartSolar.",
                now, request.Id);
            return ReplacementPaths.FreeReplacement;
        }
        if (evaluation?.Result == EligibilityResults.RequiresReview)
        {
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "FREE_REPLACEMENT_INFORMATION_REQUIRED", actorUserId,
                $"{detail}; missing: {string.Join("; ", evaluation.MissingConditions)}", now);
            AfterSalesHistory.Notify(data, item.ReportedByUserId, "FREE_REPLACEMENT_INFORMATION_REQUIRED",
                $"{request.RequestNumber}: thiết bị {pickup.OriginalSerialNumber} không sửa được; cần bổ sung thông tin còn thiếu (bằng chứng hoặc ngày bắt đầu bảo hành) để xác định quyền đổi mới miễn phí.", now, request.Id);
            AfterSalesHistory.Notify(data, request.CustomerUserId, "EQUIPMENT_NOT_REPAIRED",
                $"{request.RequestNumber}: thiết bị {pickup.OriginalSerialNumber} không sửa được. SmartSolar đang xác minh điều kiện đổi mới theo hợp đồng.", now, request.Id);
            return ReplacementPaths.InformationRequired;
        }
        AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "FREE_REPLACEMENT_NOT_ELIGIBLE", actorUserId, detail, now);
        AfterSalesHistory.Notify(data, request.CustomerUserId, "EQUIPMENT_NOT_REPAIRED",
            $"{request.RequestNumber}: thiết bị {pickup.OriginalSerialNumber} không sửa được và không thuộc diện đổi mới miễn phí theo hợp đồng. "
            + "Thiết bị sẽ được trả lại nguyên trạng; nếu muốn mua thiết bị mới, kỹ thuật viên sẽ lập báo giá mua mới khi trả thiết bị.", now, request.Id);
        AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Manager, token), "EQUIPMENT_NOT_REPAIRED",
            $"{request.RequestNumber}: {pickup.OriginalSerialNumber} could not be repaired and is not entitled to a free replacement ({string.Join(", ", evaluation?.ReasonCodes ?? [])}): "
            + "authorize the unrepaired return; a new device is sold through Flow 2 at the return visit.", now, request.Id);
        return ReplacementPaths.NotEligible;
    }
}

/// <summary>The catalog product a replacement device is registered as (validated by <see cref="ReplacementEquipment"/>).</summary>
public sealed record ReplacementProduct(Guid ProductId, string Sku, string Manufacturer, string Model, bool SameProductAsOriginal);

/// <summary>
/// Replacement equipment (2026-12-14), validated with the rules the codebase already has — no compatibility engine:
/// <list type="bullet">
/// <item>FREE replacement (warranty): exactly the original device's catalog product (<c>productId</c> optional, defaults to it; another product is refused).
/// When the original has no catalog product, or that product left the catalog, the replacement is blocked and reported (no substitution).</item>
/// <item>Paid replacement of the previous flow: a catalog product of the same installed-asset type (the purchased-replacement warranty rule).</item>
/// </list>
/// Manufacturer and model are the catalog product's (a typed value must match). Serial uniqueness is checked by the callers.
/// </summary>
public static class ReplacementEquipment
{
    public static async Task<(ReplacementProduct? Product, OperationResult<bool>? Error)> ValidateAsync(IAfterSalesUnitOfWork data, InstalledAsset original,
        Guid? productId, string? manufacturer, string? model, bool freeReplacement, CancellationToken token)
    {
        if (freeReplacement)
        {
            if (original.ProductId is not { } originalProduct)
                return (null, OperationResult<bool>.Fail(AfterSalesErrorCodes.ReplacementProductBlocked,
                    "The original device has no catalog product: the free replacement (the same product) cannot be identified. Report it; no other product is substituted.",
                    new { reason = "ORIGINAL_PRODUCT_UNKNOWN", originalAssetId = original.Id }));
            if (productId is { } chosen && chosen != originalProduct)
                return (null, OperationResult<bool>.Fail(AfterSalesErrorCodes.ReplacementProductIncompatible,
                    "A free replacement is the same catalog product as the original device.", new { productId = chosen, originalProductId = originalProduct }));
            productId = originalProduct;
        }
        if (productId is not { } id)
            return (null, OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { ["productId"] = ["Select the replacement product from the catalog."] }));
        // The lookup excludes only DELETED products: an inactive (discontinued) product is still found and accepted — a discontinued sale does not end an
        // existing warranty obligation (owner decision 2026-12-14). A deleted original product is the reported blocker below.
        if (!(await data.GetCatalogProductsAsync([id], token)).TryGetValue(id, out var product))
            return (null, freeReplacement
                ? OperationResult<bool>.Fail(AfterSalesErrorCodes.ReplacementProductBlocked,
                    "The original device's catalog product is no longer in the catalog: the free replacement is blocked. Report it; no other product is substituted.",
                    new { reason = "ORIGINAL_PRODUCT_UNAVAILABLE", originalProductId = id })
                : OperationResult<bool>.Fail(AfterSalesErrorCodes.ProductUnavailable, "The replacement product is not in the catalog."));
        var type = WarrantyCatalogHandlers.AssetScopeOf(product.ProductType);
        if (type != original.AssetType)
            return (null, OperationResult<bool>.Fail(AfterSalesErrorCodes.ReplacementProductIncompatible,
                $"{product.Name} ({product.ProductType}) cannot replace a {original.AssetType}: the replacement must be the same type of equipment.",
                new { productId = id, productType = product.ProductType, replacedAssetType = original.AssetType }));
        static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        if (manufacturer is { } m && !Same(m, product.Brand) || model is { } md && product.Model is { } catalogModel && !Same(md, catalogModel))
            return (null, OperationResult<bool>.Fail(AfterSalesErrorCodes.ReplacementProductIncompatible,
                $"The manufacturer / model typed ({manufacturer} {model}) is not the catalog product's ({product.Brand} {product.Model}).",
                new { productId = id, catalogManufacturer = product.Brand, catalogModel = product.Model }));
        return (new ReplacementProduct(id, product.Sku, product.Brand.Trim(), (product.Model ?? product.Name).Trim(), original.ProductId == id), null);
    }
}
