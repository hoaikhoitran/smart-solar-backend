using System.Text.Json;
using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Scheduling.Domain;
using SmartSolar.Modules.Warranty;
using EligibilityReasons = SmartSolar.Modules.Warranty.EligibilityReasons;

namespace SmartSolar.Modules.AfterSales;

public sealed record FactConfirmationInput(string? WarrantyType, string? Fact, string? Outcome, IReadOnlyList<Guid>? EvidenceIds, string? Reason, int ExpectedRevision);

public sealed record DiagnosisCorrectionInput(string? FaultCode, bool Unresolved, string? ObservedCondition, string? Cause, string? Diagnosis, string? RepairMethod);

public sealed record AssetWarrantyContextView(Guid AssetId, string AssetType, string Manufacturer, string Model, string? SerialNumber, int Quantity, string Status,
    string? PositionCode, Guid? ReplacesAssetId, Guid? ReplacedByAssetId, int? WarrantyMonths, DateTimeOffset? WarrantyStartsAt, DateTimeOffset? WarrantyEndsAt,
    string ContractWarrantyState, CustomerContracts.ContractWarrantyItemView? ContractWarranty, IReadOnlyList<ExtensionFact> WarrantyExtensions,
    IReadOnlyList<PriorRepair> RepairWarranties, string? OffSiteStatus, int? ReplacementDurationMonths = null, DateTimeOffset? ReplacementEndsAt = null,
    DateTimeOffset? NonOperationalSince = null);

/// <summary>An item-level repair warranty: the repaired asset (or workmanship), fault, completed scope, dates and the policy snapshot it was committed under.</summary>
public sealed record RepairWarrantyView(Guid ItemId, Guid? AssetId, string? FaultCode, string Description, string? CompletedScope, int? Months, DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt, CustomerContracts.ContractWarrantyItemView? Policy);

public sealed record ServiceItemDiagnosisView(Guid ItemId, Guid? AssetId, string Description, string? FaultCode, string? DiagnosisState, string? DiagnosisReviewNote,
    string? ObservedCondition, string? DiagnosedCause, string Coverage, string Status, string? RepairMethod, bool RepairMethodApproved, string? EligibilityResult,
    string? EligibilityWarrantyType, WarrantyEvaluation? Evaluation, int? RepairWarrantyMonths, DateTimeOffset? RepairWarrantyStartsAt, DateTimeOffset? RepairWarrantyEndsAt,
    IReadOnlyList<string>? RequiredRemedies = null, IReadOnlyList<string>? PayableRemedies = null, string? ReplacementEligibilityResult = null,
    ReplacementEligibility? ReplacementEvaluation = null, string? EntitlementOutcome = null, IReadOnlyList<string>? MissingInformation = null);

/// <summary>
/// Everything a technician needs on an assigned visit to diagnose against the contract: installed equipment with the contractual warranty of each device,
/// dates, covered / excluded faults, the installation workmanship warranty, repair warranties, warranty extensions, the disaster claim and the request's
/// diagnosed items with their evaluation.
/// </summary>
public sealed record VisitWarrantyContextView(Guid VisitId, Guid RequestId, string RequestNumber, string RequestKind, string RequestStatus, DateTimeOffset IncidentAt,
    Guid ProjectId, Guid ContractId, DateTimeOffset? HandoverAt, DateTimeOffset? InstallationWarrantyEndsAt, bool WithinInstallationWarranty,
    string WarrantyScheduleState, CustomerContracts.ContractWarrantyItemView? InstallationWarranty, IReadOnlyList<AssetWarrantyContextView> Assets,
    DisasterFact? DisasterClaim, IReadOnlyList<ServiceItemDiagnosisView> Items, int RequestRevision = 0, IReadOnlyList<SubscriptionView>? PurchasedPackages = null);

/// <summary>
/// Structured diagnosis and automatic warranty evaluation of after-sales items (Business V3). The technician selects an installed asset and a registered,
/// active, applicable fault code; the backend evaluates it against the contractual snapshots (never the mutable catalog) at the request's report time.
/// A preview persists nothing; the evaluation is recomputed and stored at submission, at a correction and at the Manager's decision.
/// </summary>
/// <summary>Whether a device item is replaced free of charge now, under which contractual rule, with the stored evaluation.</summary>
public sealed record FreeReplacementDecision(bool Entitled, string Basis, ReplacementEligibility? Evaluation);

public sealed class WarrantyDiagnosisService(IAfterSalesUnitOfWork data, IWarrantyUnitOfWork warranty, WorkingCalendar calendar, TimeProvider time)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ================================================================== shared rules (used inside the callers' transactions)

    /// <summary>
    /// Validates and applies the structured part of a diagnosed item. A registered fault: active and applicable to the asset type (or INSTALLATION workmanship
    /// for an item without asset); evaluated and stored. Unresolved: observations only, no code, no evaluation (Manager and Admin classify it).
    /// </summary>
    public async Task<OperationResult<bool>?> ApplyDiagnosisAsync(ServiceRequest request, ServiceItem item, IReadOnlyList<InstalledAsset> assets, string? faultCode,
        bool unresolved, string? observedCondition, string? cause, string? repairMethod, CancellationToken token)
    {
        var observed = Text.Trim(observedCondition, 2000);
        var method = repairMethod?.Trim().ToUpperInvariant();
        // A (re)diagnosis invalidates every earlier policy-fact confirmation of the item (they were made for the previous facts); history is kept.
        foreach (var confirmation in (await data.ListFactConfirmationsAsync(item.Id, true, token)).Where(f => f.Status == FactConfirmationStatuses.Current))
        {
            confirmation.Status = FactConfirmationStatuses.Superseded;
            confirmation.SupersededAt = time.GetUtcNow();
        }
        if (method is not null && !RepairMethods.All.Contains(method))
            return Invalid($"repairMethod must be one of {string.Join(", ", RepairMethods.All)}.");
        if (unresolved)
        {
            if (!string.IsNullOrWhiteSpace(faultCode)) return Invalid("An unresolved diagnosis has no fault code: either select a registered code or report it unresolved.");
            if (observed is null) return Invalid("Describe the observed condition of the unlisted fault (observedCondition).");
            item.FaultId = null;
            item.FaultCode = null;
            item.DiagnosisState = DiagnosisStates.Unresolved;
            item.EligibilityResult = null;
            item.EligibilityWarrantyType = null;
            item.EligibilityPolicySnapshotId = null;
            item.EligibilityJson = null;
            item.EligibilityEvaluatedAt = null;
            StoreReplacement(item, null);
        }
        else
        {
            var asset = item.AssetId is { } assetId ? assets.FirstOrDefault(a => a.Id == assetId) : null;
            var (fault, error) = await ResolveFaultAsync(faultCode, asset, token);
            if (error is not null) return error;
            item.FaultId = fault!.Id;
            item.FaultCode = fault.Code;
            item.DiagnosisState = DiagnosisStates.Classified;
            Store(item, await EvaluateAsync(request, asset, fault, token, item));
            // Free replacement is evaluated on its own terms at diagnosis (and again at the Manager's approval of the replacement device).
            StoreReplacement(item, asset is null ? null : await EvaluateReplacementAsync(request, item, asset, fault, token));
        }
        item.ObservedCondition = observed;
        item.DiagnosedCause = Text.Trim(cause, 1000);
        item.DiagnosisReviewNote = null;
        if (method != item.RepairMethod)
        {
            item.RepairMethod = method;
            item.RepairMethodApprovedByUserId = null;
            item.RepairMethodApprovedAt = null;
        }
        return null;
    }

    /// <summary>The registered fault for a new diagnosis: refused when unknown, inactive or not applicable to the equipment (400).</summary>
    public async Task<(DiagnosticFault? Fault, OperationResult<bool>? Error)> ResolveFaultAsync(string? faultCode, InstalledAsset? asset, CancellationToken token)
    {
        var code = faultCode?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(code))
            return (null, OperationResult<bool>.Fail(WarrantyErrorCodes.FaultNotApplicable,
                "Select a registered fault code (free text cannot replace it). A fault missing from the catalog is reported as unresolved."));
        var fault = await warranty.FindFaultByCodeAsync(code, token);
        if (fault is null || !fault.IsActive)
            return (null, OperationResult<bool>.Fail(WarrantyErrorCodes.FaultNotApplicable, $"{code} is not an active registered fault code."));
        var applies = asset is null ? fault.Scopes.Contains(FaultScopes.Installation) : fault.Scopes.Contains(asset.AssetType) || fault.Scopes.Contains(FaultScopes.Installation);
        return applies
            ? (fault, null)
            : (null, OperationResult<bool>.Fail(WarrantyErrorCodes.FaultNotApplicable,
                asset is null ? $"{code} is not an installation workmanship fault: select the affected device." : $"{code} does not apply to a {asset.AssetType}."));
    }

    /// <summary>Evaluates one fault on one asset (or the workmanship) of a request, from the contractual facts loaded in a few batched queries.</summary>
    public async Task<WarrantyEvaluation> EvaluateAsync(ServiceRequest request, InstalledAsset? asset, DiagnosticFault fault, CancellationToken token,
        ServiceItem? item = null)
    {
        // The item's CURRENT confirmations for this fault (a preview of a new selection has none).
        var confirmations = item is null ? [] : (await data.ListFactConfirmationsAsync(item.Id, false, token))
            .Where(f => f.Status == FactConfirmationStatuses.Current && f.FaultId == fault.Id)
            .Select(f => new PolicyFactConfirmation(f.WarrantyType, f.PolicySnapshotId, f.Fact, f.Outcome)).ToList();
        var installation = await data.GetInstallationAsync(request.ProjectId, token);
        var schedule = installation is null ? [] : await warranty.ListContractItemsAsync(installation.ContractId, token);
        var equipment = asset?.ContractWarrantyItemId is { } lineId ? (await warranty.ListContractItemsByIdsAsync([lineId], token)).FirstOrDefault() : null;
        var workmanship = schedule.FirstOrDefault(i => i.Category == WarrantyCategories.InstallationWorkmanship);
        var repairs = await PriorRepairsAsync(request, token);
        var claim = await data.FindClaimForRequestAsync(request.Id, false, token);
        var hasEvidence = (await data.ListEvidenceAsync(request.Id, token)).Any(e => e.VisitId is not null);
        // A pending disaster claim is evaluated by the same automatic rules as at submission (preview and decision agree; nothing is stored here).
        var claimStatus = claim is null ? null : (await DisasterClaimEvaluation.ResultAsync(data, request, claim, hasEvidence, token)).Status ?? claim.Status;
        var input = new EligibilityInput(fault,
            asset is null ? null : new EligibilityAsset(asset.Id, asset.AssetType, asset.Status, asset.SerialNumber, asset.WarrantyStartsAt, asset.WarrantyEndsAt,
                asset.ContractWarrantyItemId),
            request.CreatedAt, hasEvidence, equipment, workmanship, installation?.HandoverAt, request.InstallationWarrantyEndsAt,
            request.WithinRepairWarranty && repairs.Count == 0, repairs,
            asset is { AssetType: AssetTypes.Panel } ? await ExtensionsAsync(request, asset, token) : [],
            claim is null ? null : new DisasterFact(claim.Id, claimStatus!, claim.DisasterType), confirmations);
        // The contract's warranty schedule existence separates a historical contract (legacy decision) from a new one whose device is just not linked.
        return WarrantyEligibilityEngine.Evaluate(input, time.GetUtcNow()) with { ContractHasWarrantySchedule = schedule.Count > 0 };
    }

    /// <summary>The request's installation contract has no warranty schedule at all (signed before structured warranty).</summary>
    public async Task<bool> IsHistoricalContractAsync(ServiceRequest request, CancellationToken token)
        => await data.GetInstallationAsync(request.ProjectId, token) is not { } installation
           || (await warranty.ListContractItemsAsync(installation.ContractId, token)).Count == 0;

    /// <summary>
    /// Free manufacturer replacement evaluation of a diagnosed device item (<see cref="ReplacementEligibilityEngine"/>): the device's own contractual
    /// manufacturer snapshot, the replacement period computed from the ORIGINAL warranty start, the incident (report) time, the item's current replacement-fact
    /// confirmations and the request's visit evidence. Null for an item without a device.
    /// </summary>
    public async Task<ReplacementEligibility?> EvaluateReplacementAsync(ServiceRequest request, ServiceItem item, InstalledAsset? asset, DiagnosticFault? fault,
        CancellationToken token)
    {
        if (asset is null) return null;
        var installation = await data.GetInstallationAsync(request.ProjectId, token);
        var snapshot = asset.ContractWarrantyItemId is { } lineId ? (await warranty.ListContractItemsByIdsAsync([lineId], token)).FirstOrDefault() : null;
        var confirmations = fault is null ? [] : (await data.ListFactConfirmationsAsync(item.Id, false, token))
            .Where(f => f.Status == FactConfirmationStatuses.Current && f.FaultId == fault.Id)
            .Select(f => new PolicyFactConfirmation(f.WarrantyType, f.PolicySnapshotId, f.Fact, f.Outcome)).ToList();
        var hasEvidence = (await data.ListEvidenceAsync(request.Id, token)).Any(e => e.VisitId is not null);
        var input = new ReplacementEvaluationInput(fault, item.DiagnosisState == DiagnosisStates.Classified && fault is not null, installation?.ContractId,
            new EligibilityAsset(asset.Id, asset.AssetType, asset.Status, asset.SerialNumber, asset.WarrantyStartsAt, asset.WarrantyEndsAt, asset.ContractWarrantyItemId),
            snapshot, ContractWarrantySchedule.ReplacementEndsAt(snapshot, asset.WarrantyStartsAt, calendar.TimeZone), request.CreatedAt, hasEvidence, confirmations);
        return ReplacementEligibilityEngine.Evaluate(input, time.GetUtcNow());
    }

    /// <summary>
    /// The authoritative free-replacement decision of a device item, re-evaluated now and stored (used at NOT_REPAIRED, the chargeable-replacement proposal
    /// and the Manager's approval of the device):
    /// <list type="bullet">
    /// <item>MANUFACTURER coverage (or undecided) of a device whose contractual snapshot uses the INDEPENDENT model: ELIGIBLE under
    /// <see cref="ReplacementEligibilityEngine"/> (replacement period from the original start, eligible fault, confirmed facts, evidence).</item>
    /// <item>Everything signed under the previous rule (LEGACY_REMEDY_SCOPE snapshot or no snapshot) and the other warranty types (installation / repair
    /// workmanship, warranty extension): the previous contractual rule, unchanged — the item is covered by a warranty and that warranty's remedy scope lists
    /// REPLACEMENT (an unstructured legacy item covered by a warranty keeps its right).</item>
    /// </list>
    /// </summary>
    public async Task<FreeReplacementDecision> FreeReplacementAsync(ServiceRequest request, ServiceItem item, CancellationToken token)
    {
        var asset = item.AssetId is { } assetId ? await data.FindAssetAsync(assetId, false, token) : null;
        var fault = item.FaultId is { } faultId ? await warranty.FindFaultAsync(faultId, false, token) : null;
        var evaluation = await EvaluateReplacementAsync(request, item, asset, fault, token);
        var type = WarrantyTypeOf(item.Coverage);
        if (evaluation?.Basis == ReplacementBases.Independent && (type == EvaluatedWarrantyTypes.Manufacturer || item.Coverage == ItemCoverages.Pending))
        {
            StoreReplacement(item, evaluation);
            return new FreeReplacementDecision(evaluation.Result == EligibilityResults.Eligible, ReplacementBases.Independent, evaluation);
        }
        // Previous contractual rule (kept for contracts signed under it and for the non-manufacturer warranties).
        var decided = item.Coverage != ItemCoverages.Pending;
        var entitled = decided && OffSiteLabels.IsWarranty(item.Coverage) && LegacyRemedyCoversReplacement(item);
        if (evaluation is not null)
        {
            var reasons = evaluation.ReasonCodes.ToList();
            if (!decided) reasons.Add(ReplacementReasons.CoverageUndecided);
            evaluation = evaluation with
            {
                Basis = ReplacementBases.LegacyRemedyScope, ReasonCodes = reasons,
                Result = !decided ? evaluation.Result : entitled ? EligibilityResults.Eligible : EligibilityResults.NotEligible,
                Explanation = !decided ? evaluation.Explanation
                    : entitled ? $"Previous contractual rule: the item is covered by {item.Coverage} and its remedy includes replacement."
                    : $"Previous contractual rule: the item's coverage ({item.Coverage}) does not include a free replacement.",
            };
        }
        StoreReplacement(item, evaluation);
        return new FreeReplacementDecision(entitled, ReplacementBases.LegacyRemedyScope, evaluation);
    }

    /// <summary>The previous rule (before 2026-12-12), unchanged: an unstructured legacy item, or the covering warranty's remedy scope lists REPLACEMENT.</summary>
    public static bool LegacyRemedyCoversReplacement(ServiceItem item)
    {
        if (item.DiagnosisState is null || item.EligibilityJson is null) return true;
        var evaluation = JsonSerializer.Deserialize<WarrantyEvaluation>(item.EligibilityJson, Json);
        var type = WarrantyTypeOf(item.Coverage);
        return evaluation?.Candidates.FirstOrDefault(c => c.WarrantyType == type)?.RemedyScope.Contains(RemedyScopes.Replacement) == true;
    }

    public static void StoreReplacement(ServiceItem item, ReplacementEligibility? evaluation)
    {
        item.ReplacementEligibilityResult = evaluation?.Result;
        item.ReplacementEligibilityJson = evaluation is null ? null : JsonSerializer.Serialize(evaluation, Json);
        item.ReplacementEligibilityEvaluatedAt = evaluation?.EvaluatedAt;
    }

    public static ReplacementEligibility? StoredReplacement(ServiceItem item)
        => item.ReplacementEligibilityJson is { } json ? JsonSerializer.Deserialize<ReplacementEligibility>(json, Json) : null;

    public static void Store(ServiceItem item, WarrantyEvaluation evaluation)
    {
        item.EligibilityResult = evaluation.Result;
        item.EligibilityWarrantyType = evaluation.WarrantyType;
        item.EligibilityPolicySnapshotId = evaluation.PolicySnapshotId;
        item.EligibilityJson = JsonSerializer.Serialize(evaluation, Json);
        item.EligibilityEvaluatedAt = evaluation.EvaluatedAt;
    }

    /// <summary>The evaluated warranty type a coverage choice stands for (null: a coverage that grants nothing, e.g. CHARGEABLE).</summary>
    public static string? WarrantyTypeOf(string coverage) => coverage switch
    {
        ItemCoverages.ManufacturerWarranty => EvaluatedWarrantyTypes.Manufacturer,
        ItemCoverages.WarrantyExtension => EvaluatedWarrantyTypes.WarrantyExtension,
        ItemCoverages.InstallationWarranty => EvaluatedWarrantyTypes.InstallationWorkmanship,
        ItemCoverages.RepairWarranty => EvaluatedWarrantyTypes.RepairWorkmanship,
        ItemCoverages.DisasterProtection => EvaluatedWarrantyTypes.DisasterProtection,
        _ => null,
    };

    /// <summary>Warranty types that make the item free for the customer.</summary>
    private static readonly string[] FreeTypes =
        [EvaluatedWarrantyTypes.Manufacturer, EvaluatedWarrantyTypes.WarrantyExtension, EvaluatedWarrantyTypes.InstallationWorkmanship, EvaluatedWarrantyTypes.RepairWorkmanship];

    /// <summary>REQUIRES_REVIEW reasons that no new fact can resolve (records made before Business V3): decided under the legacy rules with a recorded reason.</summary>
    private static readonly string[] LegacyCompatibilityReasons = [EligibilityReasons.SnapshotMissing, EligibilityReasons.LegacyRepairWarranty];

    /// <summary>Reasons new data resolves (evidence, activation date, active asset, the damage evidence of a disaster claim): never decided around.</summary>
    private static readonly string[] FactReasons =
    [
        EligibilityReasons.EvidenceMissing, EligibilityReasons.StartNotDetermined, EligibilityReasons.AssetNotActive, EligibilityReasons.PolicyMissing,
        EligibilityReasons.DisasterClaimPending, EligibilityReasons.ConditionsUnconfirmed, EligibilityReasons.ExclusionsUnconfirmed, EligibilityReasons.EvidenceUnconfirmed,
    ];

    private static bool LegacyOnly(WarrantyCandidate c)
        => c.ReasonCodes.Any(r => LegacyCompatibilityReasons.Contains(r)) && !c.ReasonCodes.Any(r => FactReasons.Contains(r));

    /// <summary>
    /// Where an item stands in the automatic entitlement evaluation (from its stored evaluation; recomputed whenever a fact changes): DECIDED, or why it is
    /// still undecided with the information the technician must supply. Null for items that are no longer open and were never decided (declined…).
    /// </summary>
    public static (string? Outcome, IReadOnlyList<string> MissingInformation) EntitlementOf(ServiceItem item)
    {
        if (item.Coverage != ItemCoverages.Pending) return (EntitlementOutcomes.Decided, []);
        if (item.Status != ItemStatuses.Open) return (null, []);
        if (item.DiagnosisState is null) return (EntitlementOutcomes.LegacyDecisionRequired, []);
        if (DiagnosisStates.BlocksDecision(item.DiagnosisState) || item.FaultId is null) return (EntitlementOutcomes.DiagnosisUnresolved, []);
        if (item.RepairMethod is null) return (EntitlementOutcomes.InsufficientInformation, ["repairMethod"]);
        var evaluation = item.EligibilityJson is null ? null : JsonSerializer.Deserialize<WarrantyEvaluation>(item.EligibilityJson, Json);
        if (evaluation is null) return (EntitlementOutcomes.InsufficientInformation, ["evaluation"]);
        if (evaluation.Candidates.FirstOrDefault(c => c.WarrantyType == EvaluatedWarrantyTypes.DisasterProtection) is { } disaster
            && disaster.ReasonCodes.Contains(EligibilityReasons.DisasterClaimPending) && !evaluation.Candidates.Any(c => c.Result == EligibilityResults.Eligible))
            return (EntitlementOutcomes.InsufficientInformation, disaster.MissingConditions.Select(m => $"{disaster.WarrantyType}: {m}").ToList());
        var review = evaluation.Candidates.Where(c => c.Result == EligibilityResults.RequiresReview).ToList();
        if (review.Count > 0 && review.All(LegacyOnly) && !evaluation.Candidates.Any(c => c.Result == EligibilityResults.Eligible))
            return evaluation.IsHistoricalContract
                ? (EntitlementOutcomes.LegacyDecisionRequired, [])
                : (EntitlementOutcomes.InsufficientInformation, [UnlinkedDevice]);
        return (EntitlementOutcomes.InsufficientInformation,
            review.Where(c => !LegacyOnly(c)).SelectMany(c => c.MissingConditions.Select(m => $"{c.WarrantyType}: {m}")).ToList());
    }

    /// <summary>Missing information of a new contract whose device is not linked to a warranty-schedule line (never the legacy fallback).</summary>
    public const string UnlinkedDevice =
        "The device is not linked to a line of the contract's warranty schedule: the equipment record must be corrected (no legacy decision on a new contract).";

    /// <summary>A REQUIRES_REVIEW candidate no new fact can resolve (legacy record without contractual snapshot): decided under the legacy rules.</summary>
    public static bool IsLegacyOnly(WarrantyCandidate c) => LegacyOnly(c);

    /// <summary>
    /// True when a structured item may be decided by a Manager under the legacy rules (2026-12-14): its contract is HISTORICAL (no warranty schedule at all)
    /// and its only open question is the missing snapshot. A new contract never enters this fallback (an unlinked device there is missing information).
    /// Unstructured items are checked by the caller against the contract (<see cref="IsHistoricalContractAsync"/>).
    /// </summary>
    public static bool NeedsLegacyDecision(ServiceItem item)
    {
        if (item.EligibilityJson is null) return false;
        var evaluation = JsonSerializer.Deserialize<WarrantyEvaluation>(item.EligibilityJson, Json);
        if (evaluation is null || !evaluation.IsHistoricalContract || evaluation.Candidates.Any(c => c.Result == EligibilityResults.Eligible)) return false;
        var review = evaluation.Candidates.Where(c => c.Result == EligibilityResults.RequiresReview).ToList();
        return review.Count > 0 && review.All(LegacyOnly);
    }

    /// <summary>Evaluates a classified item on its own fault and device (current facts). Null when the fault is missing.</summary>
    public async Task<WarrantyEvaluation?> EvaluateItemAsync(ServiceRequest request, ServiceItem item, CancellationToken token)
    {
        var fault = item.FaultId is { } faultId ? await warranty.FindFaultAsync(faultId, false, token) : null;
        if (fault is null) return null;
        var asset = item.AssetId is { } assetId ? await data.FindAssetAsync(assetId, false, token) : null;
        return await EvaluateAsync(request, asset, fault, token, item);
    }

    /// <summary>
    /// Manager decision guard for a structured item (Business V3): the server re-evaluates (stored) and the contractual evaluation is authoritative.
    /// <list type="bullet">
    /// <item>A warranty coverage needs that warranty to be ELIGIBLE. REQUIRES_REVIEW needs the missing data (evidence, activation date, damage evidence…)
    /// and a re-evaluation; only a legacy record without any contractual snapshot is decided under the legacy rules, with a reason.</item>
    /// <item>CHARGEABLE or DISASTER_PROTECTION is refused while a free warranty is ELIGIBLE: a reason never overrides the policy. A wrong diagnosis is corrected
    /// (fault code / facts) and re-evaluated instead. Disaster support is refused while the incident is covered free; charging is refused while an approved claim applies.</item>
    /// <item>NOT_ELIGIBLE is never overridden into coverage.</item>
    /// </list>
    /// Partial remedies (charging only the labor / transport / parts a covered policy excludes) are not supported by the item model yet: the whole item follows
    /// its coverage (reported as an open decision).
    /// </summary>
    public async Task<OperationResult<bool>?> CoverageProblemAsync(ServiceRequest request, ServiceItem item, string coverage, string? reason, CancellationToken token,
        string? repairMethod = null)
    {
        var method = repairMethod ?? item.RepairMethod;
        // A covered fault does not imply every remedy: the approved method's work must be inside the contractual remedy scope (disaster support is a
        // separate, partial mechanism with its own limits).
        IReadOnlyList<string> Uncovered(WarrantyCandidate c)
            => c.WarrantyType == EvaluatedWarrantyTypes.DisasterProtection ? [] : RequiredRemedies(method, item).Where(r => !Covers(c.RemedyScope, r)).ToList();
        // Partial coverage is recomputed by every decision (null unless a warranty covers the item only partly).
        item.ChargeableRemedies = null;
        if (item.DiagnosisState is null) return null;
        if (DiagnosisStates.BlocksDecision(item.DiagnosisState))
            return OperationResult<bool>.Fail(AfterSalesErrorCodes.DiagnosisUnresolved,
                $"Item {item.Id}: the diagnosis is {item.DiagnosisState}; it must be classified with a registered fault code first.");
        var fault = item.FaultId is { } faultId ? await warranty.FindFaultAsync(faultId, false, token) : null;
        if (fault is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.DiagnosisUnresolved, $"Item {item.Id}: its fault code is missing.");
        var asset = item.AssetId is { } assetId ? await data.FindAssetAsync(assetId, false, token) : null;
        var evaluation = await EvaluateAsync(request, asset, fault, token, item);
        Store(item, evaluation);
        var hasReason = !string.IsNullOrWhiteSpace(reason);
        var eligibleFree = evaluation.Candidates.FirstOrDefault(c => c.Result == EligibilityResults.Eligible && FreeTypes.Contains(c.WarrantyType));
        // 2026-12-18: disaster protection never subsidizes a new replacement device, so a claim (approved or pending) plays no part in a REPLACEMENT decision.
        var replacementMethod = method == RepairMethods.Replacement;
        var disaster = evaluation.Candidates.FirstOrDefault(c => c.WarrantyType == EvaluatedWarrantyTypes.DisasterProtection);
        var unresolvedReview = evaluation.Candidates.FirstOrDefault(c => c.Result == EligibilityResults.RequiresReview && !LegacyOnly(c)
                                                                         && !(replacementMethod && c.WarrantyType == EvaluatedWarrantyTypes.DisasterProtection));
        var type = WarrantyTypeOf(coverage);

        OperationResult<bool> Refuse(string code, string message) => OperationResult<bool>.Fail(code, $"Item {item.Id}: {message}", new { evaluation });

        if (type is not null && FreeTypes.Contains(type))
        {
            var candidate = evaluation.Candidates.FirstOrDefault(c => c.WarrantyType == type);
            if (candidate is null || candidate.Result == EligibilityResults.NotEligible)
                return Refuse(AfterSalesErrorCodes.CoverageNotSupported, $"{coverage} is not supported by the contractual evaluation ({candidate?.Explanation ?? "no such warranty applies"}).");
            // A free manufacturer REPLACEMENT under an INDEPENDENT snapshot needs its own eligibility (2026-12-12): never the coverage or REPLACEMENT in the
            // remedy scope alone. A legacy snapshot keeps the previous rule.
            if (type == EvaluatedWarrantyTypes.Manufacturer && method == RepairMethods.Replacement)
            {
                var replacement = await EvaluateReplacementAsync(request, item, asset, fault, token);
                StoreReplacement(item, replacement);
                // Contracts signed under the previous rule keep it (the remedy-scope logic below decides, as before).
                if (replacement is { Basis: ReplacementBases.Independent } && replacement.Result != EligibilityResults.Eligible)
                    return OperationResult<bool>.Fail(WarrantyErrorCodes.ReplacementNotEligible,
                        $"Item {item.Id}: the device is not eligible for a free manufacturer replacement ({replacement?.Explanation ?? "no device"}): decide a repair method, "
                        + "or confirm the missing replacement facts; a new device the customer pays for is bought through the REPLACEMENT_PURCHASE workflow.", new { replacement });
            }
            if (candidate.Result == EligibilityResults.Eligible && Uncovered(candidate) is { Count: > 0 } notCovered)
            {
                // Partial warranty: the uncovered remedies become the item's only payable part (REPAIR / LABOR quoted as labor, PARTS / an uncovered REPLACEMENT
                // device as parts, TRANSPORT as transport), even when the core remedy itself is uncovered (e.g. parts-only coverage: the customer pays the repair
                // labor only). No remedy is ever treated as covered unless the policy lists it explicitly. Disaster support never combines with partial coverage.
                // Blocked only when nothing of the method is covered, or when a payable and a covered remedy fall into the same quotation kind (inseparable).
                var covered = RequiredRemedies(method, item).Except(notCovered).ToList();
                var overlap = notCovered.Select(KindOf).Intersect(covered.Select(KindOf)).ToList();
                if (covered.Count == 0 || overlap.Count > 0)
                    return Refuse(AfterSalesErrorCodes.PartialRemedyUndetermined,
                        covered.Count == 0
                            ? $"the {type} policy covers this fault but none of the {method} method's remedies ({string.Join(", ", candidate.RemedyScope)}): choose a method within its scope."
                            : $"the {type} policy's covered and uncovered remedies of the {method} method cannot be priced apart ({string.Join(", ", overlap)}): choose another method.");
                item.ChargeableRemedies = string.Join(",", notCovered.OrderBy(r => r, StringComparer.Ordinal));
            }
            if (candidate.Result == EligibilityResults.RequiresReview)
            {
                if (!LegacyOnly(candidate))
                    return Refuse(AfterSalesErrorCodes.EvaluationFactsMissing,
                        $"the evaluation needs more facts ({string.Join("; ", candidate.MissingConditions)}): add them (evidence, activation date, damage evidence) and decide again.");
                if (!hasReason)
                    return Refuse(AfterSalesErrorCodes.ReasonRequired, "a record without contractual snapshot is decided under the legacy rules: record the verified facts in the reason.");
            }
            if (type == EvaluatedWarrantyTypes.RepairWorkmanship && candidate.SourceId is { } sourceItem) item.RepairWarrantySourceItemId = sourceItem;
            return null;
        }
        if (eligibleFree is not null)
            return Refuse(AfterSalesErrorCodes.CoverageNotSupported,
                $"the {eligibleFree.WarrantyType} warranty is ELIGIBLE: decide that coverage — any component its remedy scope does not cover is computed as payable by the "
                + "server. The covered work is never charged; if the diagnosis is wrong, correct the fault code and re-evaluate.");
        if (coverage == ItemCoverages.DisasterProtection)
        {
            if (replacementMethod) return Refuse(AfterSalesErrorCodes.DisasterReplacementExcluded, DisasterProtectionTerms.ReplacementExclusionReason);
            return disaster?.Result == EligibilityResults.Eligible ? null
                : Refuse(AfterSalesErrorCodes.CoverageNotSupported, disaster?.Explanation ?? "no disaster-protection claim applies.");
        }
        // CHARGEABLE (non-coverage). A REPLACEMENT is never subsidized: it is chargeable (bought through REPLACEMENT_PURCHASE) whatever the claim.
        if (disaster?.Result == EligibilityResults.Eligible && !replacementMethod)
            return Refuse(AfterSalesErrorCodes.CoverageNotSupported, "an approved disaster-protection claim applies: decide the item as DISASTER_PROTECTION.");
        if (unresolvedReview is not null)
            return Refuse(AfterSalesErrorCodes.EvaluationFactsMissing,
                $"the {unresolvedReview.WarrantyType} evaluation needs more facts ({string.Join("; ", unresolvedReview.MissingConditions)}) before non-coverage can be confirmed.");
        if (evaluation.Candidates.Any(c => c.Result == EligibilityResults.RequiresReview) && !hasReason)
            return Refuse(AfterSalesErrorCodes.ReasonRequired, "a legacy record without contractual snapshot: record why it is not covered under the legacy rules.");
        return null;
    }

    // ================================================================== technician

    public async Task<OperationResult<VisitWarrantyContextView>> GetContextAsync(Guid technicianUserId, Guid visitId, CancellationToken cancellationToken)
    {
        var (visit, request) = await OwnedVisitAsync(technicianUserId, visitId, cancellationToken);
        if (request is null) return OperationResult<VisitWarrantyContextView>.Fail(AfterSalesErrorCodes.VisitNotFound, "Visit was not found.");
        return OperationResult<VisitWarrantyContextView>.Ok(await ContextAsync(visit!.Id, request, cancellationToken));
    }

    /// <summary>Lightweight evaluation for the technician's current selection (asset + fault code). Nothing is stored.</summary>
    public async Task<OperationResult<WarrantyEvaluation>> PreviewAsync(Guid technicianUserId, Guid visitId, Guid? assetId, string? faultCode,
        CancellationToken cancellationToken)
    {
        var (_, request) = await OwnedVisitAsync(technicianUserId, visitId, cancellationToken);
        if (request is null) return OperationResult<WarrantyEvaluation>.Fail(AfterSalesErrorCodes.VisitNotFound, "Visit was not found.");
        InstalledAsset? asset = null;
        if (assetId is { } id)
        {
            asset = await data.FindAssetAsync(id, false, cancellationToken);
            if (asset is null || asset.ProjectId != request.ProjectId) return OperationResult<WarrantyEvaluation>.Fail(AfterSalesErrorCodes.AssetNotFound, "Asset was not found.");
        }
        var (fault, error) = await ResolveFaultAsync(faultCode, asset, cancellationToken);
        return error is not null ? error.As<WarrantyEvaluation>() : OperationResult<WarrantyEvaluation>.Ok(await EvaluateAsync(request, asset, fault!, cancellationToken));
    }

    /// <summary>
    /// The visit's technician completes or corrects the diagnosis of an OPEN, undecided item (an unresolved fault now in the catalog, a changed repair method,
    /// or a correction a Manager asked for). Re-evaluated, stored and decided automatically (2026-12-14).
    /// </summary>
    public async Task<OperationResult<VisitWarrantyContextView>> CorrectAsync(Guid technicianUserId, Guid visitId, Guid itemId, DiagnosisCorrectionInput input,
        CancellationToken cancellationToken)
    {
        var diagnosis = input.Diagnosis is null ? null : Text.Trim(input.Diagnosis, 2000);
        var outcome = await RunAsync(async token =>
        {
            var visit = await data.FindVisitAsync(visitId, false, token);
            if (visit is null || visit.TechnicianUserId != technicianUserId) return OperationResult<bool>.Fail(AfterSalesErrorCodes.VisitNotFound, "Visit was not found.");
            var request = (await data.FindRequestAsync(visit.RequestId, true, token))!;
            if (ServiceRequestStatuses.IsFinal(request.Status)) return Bad("The request is closed.");
            var item = (await data.ListItemsAsync(request.Id, true, token)).FirstOrDefault(i => i.Id == itemId);
            if (item is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.ItemNotFound, "Item was not found.");
            if (item.Status != ItemStatuses.Open || item.Coverage != ItemCoverages.Pending)
                return Bad("Only an open item whose coverage is not decided yet can be re-diagnosed.");
            // An item recorded before structured diagnosis may be classified now (its only path on a contract that has a warranty schedule).
            var assets = await data.ListAssetsAsync(request.ProjectId, false, token);
            if (await ApplyDiagnosisAsync(request, item, assets, input.FaultCode, input.Unresolved, input.ObservedCondition ?? item.ObservedCondition, input.Cause,
                    input.RepairMethod ?? item.RepairMethod, token) is { } problem)
                return problem;
            if (diagnosis is not null) item.Diagnosis = diagnosis;
            var now = time.GetUtcNow();
            item.UpdatedAt = now;
            // Any decision reviewed on the previous diagnosis is now stale (the request revision is its concurrency token).
            request.Revision++;
            request.UpdatedAt = now;
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "DIAGNOSIS_CORRECTED", technicianUserId,
                $"item {item.Id}: {item.DiagnosisState} {item.FaultCode}; evaluation {item.EligibilityResult ?? "-"} {item.EligibilityWarrantyType}", now);
            // 2026-12-14: decided automatically on the corrected facts (an unresolved fault still waits for its classification).
            await AutomaticCoverage.RunAsync(data, this, request, technicianUserId, now, token);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return outcome.Succeeded ? await GetContextAsync(technicianUserId, visitId, cancellationToken) : outcome.As<VisitWarrantyContextView>();
    }

    // ================================================================== manager

    /// <summary>
    /// Manager: asks the technician to correct the fault code, add evidence or re-inspect an OPEN, undecided item (reason mandatory). The item blocks the
    /// coverage decision and any quotation until the technician corrects it.
    /// </summary>
    public async Task<OperationResult<bool>> RequestCorrectionAsync(Guid managerUserId, Guid requestId, Guid itemId, string? reason, CancellationToken cancellationToken)
    {
        // Business V3: enforced in the handler, not only by the route (legacy routes and other callers cannot bypass it).
        if (await RoleProblemAsync(managerUserId, RoleCodes.Manager, cancellationToken) is { } forbidden) return forbidden.As<bool>();
        var text = Text.Trim(reason, 1000);
        if (text is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.ReasonRequired, "A reason is required.");
        return await RunAsync(async token =>
        {
            var request = await data.FindRequestAsync(requestId, true, token);
            if (request is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.RequestNotFound, "Request was not found.");
            if (ServiceRequestStatuses.IsFinal(request.Status)) return Bad("The request is closed.");
            var item = (await data.ListItemsAsync(requestId, true, token)).FirstOrDefault(i => i.Id == itemId);
            if (item is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.ItemNotFound, "Item was not found.");
            if (item.Status != ItemStatuses.Open || item.Coverage != ItemCoverages.Pending) return Bad("Only an open, undecided item can be returned for correction.");
            if (item.DiagnosisState is null) return Bad("This item was recorded before structured diagnosis.");
            var now = time.GetUtcNow();
            item.DiagnosisState = DiagnosisStates.CorrectionRequired;
            item.DiagnosisReviewNote = text;
            item.UpdatedAt = now;
            request.Revision++;
            request.UpdatedAt = now;
            AfterSalesHistory.Record(data, EventSubjects.Request, requestId, "DIAGNOSIS_CORRECTION_REQUESTED", managerUserId, $"item {item.Id}: {text}", now);
            AfterSalesHistory.Notify(data, item.ReportedByUserId, "DIAGNOSIS_CORRECTION_REQUESTED", $"{request.RequestNumber}: the Manager asked to correct a diagnosis: {text}", now, requestId);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>
    /// Re-runs the automatic entitlement evaluation of a request's open, undecided items on the facts already recorded (2026-12-14). The transition path of
    /// requests that waited for a Manager decision before this change, and a refresh after a fact outside the request changed (a recorded warranty activation,
    /// a decided claim). Nothing is decided that the rules do not decide; an actor never influences the result. Staff: Manager or Admin.
    /// </summary>
    public async Task<OperationResult<IReadOnlyList<ItemEntitlementOutcome>>> ReevaluateForStaffAsync(Guid staffUserId, Guid requestId, CancellationToken cancellationToken)
    {
        if (await RoleProblemAsync(staffUserId, RoleCodes.Manager, cancellationToken) is not null
            && await RoleProblemAsync(staffUserId, RoleCodes.Admin, cancellationToken) is { } forbidden)
            return forbidden.As<IReadOnlyList<ItemEntitlementOutcome>>();
        return await ReevaluateAsync(staffUserId, requestId, cancellationToken);
    }

    /// <summary>The technician's re-evaluation of their own visit's request (see <see cref="ReevaluateForStaffAsync"/>).</summary>
    public async Task<OperationResult<IReadOnlyList<ItemEntitlementOutcome>>> ReevaluateForTechnicianAsync(Guid technicianUserId, Guid visitId,
        CancellationToken cancellationToken)
    {
        var (_, request) = await OwnedVisitAsync(technicianUserId, visitId, cancellationToken);
        if (request is null) return OperationResult<IReadOnlyList<ItemEntitlementOutcome>>.Fail(AfterSalesErrorCodes.VisitNotFound, "Visit was not found.");
        return await ReevaluateAsync(technicianUserId, request.Id, cancellationToken);
    }

    private async Task<OperationResult<IReadOnlyList<ItemEntitlementOutcome>>> ReevaluateAsync(Guid actorUserId, Guid requestId, CancellationToken cancellationToken)
    {
        IReadOnlyList<ItemEntitlementOutcome> outcomes = [];
        var result = await RunAsync(async token =>
        {
            var request = await data.FindRequestAsync(requestId, true, token);
            if (request is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.RequestNotFound, "Request was not found.");
            if (ServiceRequestStatuses.IsFinal(request.Status)) return Bad("The request is closed.");
            outcomes = await AutomaticCoverage.RunAsync(data, this, request, actorUserId, time.GetUtcNow(), token);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return result.Succeeded ? OperationResult<IReadOnlyList<ItemEntitlementOutcome>>.Ok(outcomes) : result.As<IReadOnlyList<ItemEntitlementOutcome>>();
    }

    /// <summary>Structured diagnosis of every item of a request (staff and technician views).</summary>
    public async Task<IReadOnlyList<ServiceItemDiagnosisView>> ItemsAsync(Guid requestId, CancellationToken cancellationToken)
        => (await data.ListItemsAsync(requestId, false, cancellationToken)).Select(ItemView).ToList();

    /// <summary>Business V3 role ownership: null when the actor is an active holder of <paramref name="role"/>.</summary>
    private async Task<OperationResult<bool>?> RoleProblemAsync(Guid userId, string role, CancellationToken token)
        => await data.IsActiveUserWithRoleAsync(userId, role, token) ? null
            : OperationResult<bool>.Fail(AfterSalesErrorCodes.RoleNotAuthorized, $"Only an active {role} can perform this step.");

    // ================================================================== internals

    private async Task<VisitWarrantyContextView> ContextAsync(Guid visitId, ServiceRequest request, CancellationToken token)
    {
        var installation = (await data.GetInstallationAsync(request.ProjectId, token))!;
        var schedule = await warranty.ListContractItemsAsync(installation.ContractId, token);
        var assets = (await data.ListAssetsAsync(request.ProjectId, false, token)).ToList();
        var linked = (await warranty.ListContractItemsByIdsAsync(assets.Where(a => a.ContractWarrantyItemId is not null).Select(a => a.ContractWarrantyItemId!.Value).Distinct().ToList(), token))
            .ToDictionary(i => i.Id);
        var replacedBy = await data.GetReplacedByAsync(assets.Select(a => a.Id).ToList(), token);
        var offSite = (await data.ListActivePickupItemsForAssetsAsync(assets.Select(a => a.Id).ToList(), token)).GroupBy(p => p.AssetId).ToDictionary(g => g.Key, g => g.First().Status);
        var repairs = await PriorRepairsAsync(request, token);
        var claim = await data.FindClaimForRequestAsync(request.Id, false, token);
        var views = new List<AssetWarrantyContextView>();
        foreach (var a in assets)
        {
            var line = a.ContractWarrantyItemId is { } id && linked.TryGetValue(id, out var found) ? found : null;
            var state = line is null ? (schedule.Count == 0 ? "NOT_RECORDED" : "NOT_LINKED") : line.Status;
            views.Add(new AssetWarrantyContextView(a.Id, a.AssetType, a.Manufacturer, a.Model, a.SerialNumber, a.Quantity, a.Status, a.PositionCode, a.ReplacesAssetId,
                replacedBy.TryGetValue(a.Id, out var by) ? by : null, a.WarrantyMonths, Local(a.WarrantyStartsAt), Local(a.WarrantyEndsAt), state,
                line is null ? null : CustomerContracts.ContractWarrantyItemView.From(line),
                a.AssetType == AssetTypes.Panel ? await ExtensionsAsync(request, a, token) : [], repairs.Where(r => r.AssetId == a.Id).ToList(),
                offSite.TryGetValue(a.Id, out var status) ? status : null, line?.ReplacementDurationMonths,
                Local(ContractWarrantySchedule.ReplacementEndsAt(line, a.WarrantyStartsAt, calendar.TimeZone)), Local(a.NonOperationalSince)));
        }
        var workmanship = schedule.FirstOrDefault(i => i.Category == WarrantyCategories.InstallationWorkmanship);
        return new VisitWarrantyContextView(visitId, request.Id, request.RequestNumber, request.Kind, request.Status, Local(request.CreatedAt)!.Value, request.ProjectId,
            installation.ContractId, Local(installation.HandoverAt), Local(request.InstallationWarrantyEndsAt), request.WithinInstallationWarranty,
            schedule.Count == 0 ? "NOT_RECORDED" : schedule.Any(i => i.Status == ContractWarrantyItemStatuses.PolicyMissing) ? "INCOMPLETE" : "COMPLETE",
            workmanship is null ? null : CustomerContracts.ContractWarrantyItemView.From(workmanship), views,
            claim is null ? null : new DisasterFact(claim.Id, claim.Status, claim.DisasterType), await ItemsAsync(request.Id, token), request.Revision,
            // Purchased packages (warranty extension of a panel, disaster protection…) next to the original warranty, with their entitlement state.
            await new AfterSalesViews(data, calendar, time).PurchasedPackagesAsync(request.ProjectId, token));
    }

    private ServiceItemDiagnosisView ItemView(ServiceItem i) => ItemViewCore(i) with
    {
        EntitlementOutcome = EntitlementOf(i).Outcome, MissingInformation = EntitlementOf(i).MissingInformation,
    };

    private ServiceItemDiagnosisView ItemViewCore(ServiceItem i) => new(i.Id, i.AssetId, i.Description, i.FaultCode, i.DiagnosisState, i.DiagnosisReviewNote,
        i.ObservedCondition, i.DiagnosedCause, i.Coverage, i.Status, i.RepairMethod, i.RepairMethodApprovedAt is not null, i.EligibilityResult, i.EligibilityWarrantyType,
        i.EligibilityJson is null ? null : JsonSerializer.Deserialize<WarrantyEvaluation>(i.EligibilityJson, Json), i.RepairWarrantyMonths, Local(i.RepairWarrantyStartsAt),
        Local(i.RepairWarrantyEndsAt),
        i.DiagnosisState is null ? null : RequiredRemedies(i.RepairMethod, i), string.IsNullOrEmpty(i.ChargeableRemedies) ? null : ItemCoverages.ChargeableOf(i),
        i.ReplacementEligibilityResult, StoredReplacement(i) is { } r
            ? r with { ReplacementStartsAt = Local(r.ReplacementStartsAt), ReplacementEndsAt = Local(r.ReplacementEndsAt), IncidentAt = Local(r.IncidentAt)!.Value,
                EvaluatedAt = Local(r.EvaluatedAt)!.Value }
            : null);

    /// <summary>Item-level repair warranties of earlier requests of the installation (the request itself excluded).</summary>
    private async Task<IReadOnlyList<PriorRepair>> PriorRepairsAsync(ServiceRequest request, CancellationToken token)
    {
        var items = (await data.ListRepairWarrantyItemsAsync(request.ProjectId, token))
            .Where(i => i.RequestId != request.Id && i.RepairWarrantyStartsAt is not null && i.RepairWarrantyEndsAt is not null).ToList();
        var snapshots = (await warranty.ListContractItemsByIdsAsync(items.Where(i => i.RepairWarrantySnapshotId is not null)
            .Select(i => i.RepairWarrantySnapshotId!.Value).ToList(), token)).ToDictionary(s => s.Id);
        return items.Select(i => new PriorRepair(i.RequestId, i.Id, i.AssetId, i.FaultCode, i.RepairWarrantyStartsAt!.Value, i.RepairWarrantyEndsAt!.Value,
            i.RepairWarrantySnapshotId, i.RepairWarrantySnapshotId is { } id && snapshots.TryGetValue(id, out var s) ? s : null, i.WorkResult)).ToList();
    }

    /// <summary>
    /// The remedies the approved method's work consists of (business mapping, Business V3): ON_SITE = REPAIR + LABOR; OFF_SITE = REPAIR + LABOR + TRANSPORT;
    /// REPLACEMENT = REPLACEMENT + LABOR; PARTS whenever the technician recorded required parts for a repair.
    /// </summary>
    /// <summary>
    /// Whether a policy remedy scope covers a required remedy. Remedies are distinct contractual rights: a full-device REPLACEMENT is covered only by an explicit
    /// REPLACEMENT entitlement (PARTS coverage never implies it).
    /// </summary>
    public static bool Covers(IReadOnlyList<string> scope, string remedy) => scope.Contains(remedy);

    /// <summary>The quotation component kind a payable remedy is priced as.</summary>
    public static string KindOf(string remedy) => remedy switch
    {
        RemedyScopes.Repair or RemedyScopes.Labor => RemedyScopes.Labor,
        RemedyScopes.Parts or RemedyScopes.Replacement => RemedyScopes.Parts,
        _ => RemedyScopes.Transport,
    };

    /// <summary>The quotation component kinds a partly covered item may be charged for (derived from its payable remedies).</summary>
    public static IReadOnlyList<string> PayableKinds(ServiceItem item) => ItemCoverages.ChargeableOf(item).Select(KindOf).Distinct().ToList();

    /// <summary>The remedy without which a warranty does not pay for the method at all (REPAIR, or REPLACEMENT).</summary>
    public static string? CoreRemedy(string? method) => method switch
    {
        RepairMethods.OnSite or RepairMethods.OffSite => RemedyScopes.Repair,
        RepairMethods.Replacement => RemedyScopes.Replacement,
        _ => null,
    };

    public static IReadOnlyList<string> RequiredRemedies(string? method, ServiceItem item)
    {
        var parts = !string.IsNullOrWhiteSpace(item.RequiredParts);
        return method switch
        {
            RepairMethods.OnSite => parts ? [RemedyScopes.Repair, RemedyScopes.Labor, RemedyScopes.Parts] : [RemedyScopes.Repair, RemedyScopes.Labor],
            RepairMethods.OffSite => parts
                ? [RemedyScopes.Repair, RemedyScopes.Labor, RemedyScopes.Transport, RemedyScopes.Parts]
                : [RemedyScopes.Repair, RemedyScopes.Labor, RemedyScopes.Transport],
            RepairMethods.Replacement => [RemedyScopes.Replacement, RemedyScopes.Labor],
            _ => [],
        };
    }

    /// <summary>
    /// Manager (correction mechanism, 2026-12-14): corrects one policy fact before the entitlement is decided or finalized — same rules as the technician's
    /// <see cref="RecordTechnicianFactAsync"/>, plus at least one evidence row of the request and a reason (audited as POLICY_FACT_CORRECTED). It records a
    /// fact only: the backend decides the entitlement, a Manager never grants warranty or replacement. The normal workflow needs no Manager step.
    /// </summary>
    public async Task<OperationResult<bool>> ConfirmFactAsync(Guid managerUserId, Guid requestId, Guid itemId, FactConfirmationInput input, CancellationToken cancellationToken)
    {
        if (await RoleProblemAsync(managerUserId, RoleCodes.Manager, cancellationToken) is { } forbidden) return forbidden;
        if (input.EvidenceIds is not { Count: > 0 }) return Invalid("A Manager correction names the evidence rows of the request it relies on (evidenceIds).");
        return await RecordFactAsync(managerUserId, requestId, itemId, input, cancellationToken, "POLICY_FACT_CORRECTED");
    }

    /// <summary>
    /// Technician (2026-12-14): records one inspection fact of an item of their own visit's request — the policy CONDITIONS (SATISFIED / NOT_SATISFIED), the
    /// EXCLUSIONS assessment (NOT_APPLICABLE / APPLIES), the EVIDENCE (SUFFICIENT / INSUFFICIENT, naming the evidence rows), and for a free replacement the
    /// DEFECT_CAUSE (PRODUCT_DEFECT / NOT_PRODUCT_DEFECT) and the replacement conditions / exclusions — for the warranty type and its contract snapshot. The
    /// backend then re-evaluates and decides the coverage automatically (no Manager approval) and, for a device whose off-site repair already failed, its
    /// free-replacement path. OPTIONAL (2026-12-14): eligibility never waits for a fact; a recorded fact applies only what it establishes (an exclusion that
    /// applies, unmet conditions, not a product defect, insufficient evidence). A fact never grants anything by itself; finalized entitlements do not change.
    /// </summary>
    public async Task<OperationResult<VisitWarrantyContextView>> RecordTechnicianFactAsync(Guid technicianUserId, Guid visitId, Guid itemId, FactConfirmationInput input,
        CancellationToken cancellationToken)
    {
        var (visit, request) = await OwnedVisitAsync(technicianUserId, visitId, cancellationToken);
        if (request is null) return OperationResult<VisitWarrantyContextView>.Fail(AfterSalesErrorCodes.VisitNotFound, "Visit was not found.");
        if (visit!.Status is VisitStatuses.Cancelled or VisitStatuses.Declined)
            return OperationResult<VisitWarrantyContextView>.Fail(AfterSalesErrorCodes.InvalidState, "This visit is no longer yours to report on.");
        var recorded = await RecordFactAsync(technicianUserId, request.Id, itemId, input, cancellationToken);
        return recorded.Succeeded ? await GetContextAsync(technicianUserId, visitId, cancellationToken) : recorded.As<VisitWarrantyContextView>();
    }

    /// <summary>
    /// Records one policy fact of a structured item for the evaluated warranty type and its policy snapshot (reason required; evidence rows of the request;
    /// EVIDENCE = SUFFICIENT needs at least one). Supersedes the earlier record of that fact, re-evaluates and stores the result, bumps the request revision,
    /// then lets the backend decide (coverage of an undecided item; replacement path of a failed off-site repair). Never grants coverage by itself.
    /// </summary>
    private async Task<OperationResult<bool>> RecordFactAsync(Guid actorUserId, Guid requestId, Guid itemId, FactConfirmationInput input, CancellationToken cancellationToken,
        string eventType = "POLICY_FACT_CONFIRMED")
    {
        var fact = input.Fact?.Trim().ToUpperInvariant();
        var outcome = input.Outcome?.Trim().ToUpperInvariant();
        var type = input.WarrantyType?.Trim().ToUpperInvariant();
        var reason = Text.Trim(input.Reason, 1000);
        if (fact is null || !PolicyFacts.All.Contains(fact) || outcome is null || !PolicyFacts.OutcomesOf(fact).Contains(outcome) || type is null)
            return Invalid($"fact must be one of {string.Join(", ", PolicyFacts.All)} with its outcome; warrantyType is required.");
        if (reason is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.ReasonRequired, "Record what the evidence shows (reason).");
        var evidenceIds = (input.EvidenceIds ?? []).Distinct().ToList();
        if (evidenceIds.Count > 20) return Invalid("At most 20 evidence rows.");
        return await RunAsync(async token =>
        {
            var request = await data.FindRequestAsync(requestId, true, token);
            if (request is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.RequestNotFound, "Request was not found.");
            if (request.Revision != input.ExpectedRevision)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.StaleRevision, "The request changed meanwhile. Reload and try again.", new { currentRevision = request.Revision });
            if (ServiceRequestStatuses.IsFinal(request.Status)) return Bad("The request is closed.");
            var item = (await data.ListItemsAsync(requestId, true, token)).FirstOrDefault(i => i.Id == itemId);
            if (item is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.ItemNotFound, "Item was not found.");
            // Free-replacement facts (and the manufacturer evidence they rely on) may be confirmed after the coverage decision, e.g. while the device is off site:
            // they decide only the replacement, never the item's coverage.
            var replacementFact = PolicyFacts.Replacement.Contains(fact)
                                  || fact == PolicyFacts.Evidence && type == EvaluatedWarrantyTypes.Manufacturer && item.Coverage != ItemCoverages.Pending;
            if (replacementFact)
            {
                if (type != EvaluatedWarrantyTypes.Manufacturer) return Invalid("Replacement facts belong to the MANUFACTURER warranty.");
                if (item.Status is ItemStatuses.Done or ItemStatuses.Declined || item.DiagnosisState != DiagnosisStates.Classified || item.FaultId is null
                    || item.AssetId is null || item.Coverage is not (ItemCoverages.Pending or ItemCoverages.ManufacturerWarranty))
                    return Bad("Replacement facts are confirmed on an open device item with a classified diagnosis, undecided or covered by the manufacturer warranty.");
            }
            else if (item.Status != ItemStatuses.Open || item.Coverage != ItemCoverages.Pending || item.DiagnosisState != DiagnosisStates.Classified || item.FaultId is null)
                return Bad("Policy facts are confirmed on an open, undecided item with a classified diagnosis.");
            // A finalized free-replacement entitlement (recorded when the off-site repair failed) is never rewritten by a later fact.
            var pickups = replacementFact ? await OffSiteEntitlement.PickupsOfAsync(data, item, true, token) : [];
            if (pickups.FirstOrDefault(p => OffSiteEntitlement.IsFinal(p, item)) is { } finalized)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ReplacementEntitlementFinalized,
                    $"The free-replacement entitlement of {finalized.OriginalSerialNumber} was finalized when the failed repair was recorded "
                    + $"({item.ReplacementEligibilityResult ?? finalized.ReplacementFunding}); it is not changed by new facts.");
            var faultId = item.FaultId!.Value;
            var evidence = (await data.ListEvidenceAsync(requestId, token)).Select(e => e.Id).ToHashSet();
            if (evidenceIds.Any(id => !evidence.Contains(id))) return Invalid("Every evidence id must be an evidence row of this request.");
            if (fact == PolicyFacts.Evidence && outcome == PolicyFacts.Sufficient && evidenceIds.Count == 0)
                return Invalid("Name the evidence rows that satisfy the policy's evidence requirement.");
            var fault = (await warranty.FindFaultAsync(faultId, false, token))!;
            var asset = item.AssetId is { } assetId ? await data.FindAssetAsync(assetId, false, token) : null;
            Guid snapshotId;
            if (replacementFact)
            {
                // The device's own manufacturer snapshot (the one the replacement is decided on).
                if (asset?.ContractWarrantyItemId is not { } lineId) return Bad("The device has no contractual manufacturer snapshot: there is no replacement fact to confirm.");
                snapshotId = lineId;
            }
            else
            {
                var candidate = (await EvaluateAsync(request, asset, fault, token, item)).Candidates.FirstOrDefault(c => c.WarrantyType == type);
                if (candidate?.PolicySnapshotId is not { } candidateSnapshot)
                    return Bad($"No contractual {type} policy snapshot applies to this item: there is no policy fact to confirm.");
                snapshotId = candidateSnapshot;
            }
            var policy = (await warranty.ListContractItemsByIdsAsync([snapshotId], token)).FirstOrDefault();
            if (PolicyFacts.Replacement.Contains(fact) && policy?.ReplacementTermsModel != ReplacementTermsModels.Independent)
                return Bad("The contract was signed under the previous replacement rule (remedy scope): it has no replacement facts to confirm.");
            if (PolicyFacts.Replacement.Contains(fact) && policy!.ReplacementDurationMonths is null)
                return Bad("The contractual manufacturer policy grants no free replacement: there is no replacement fact to confirm.");
            var text = fact switch
            {
                PolicyFacts.Conditions => policy?.Conditions,
                PolicyFacts.Exclusions => policy?.Exclusions,
                PolicyFacts.ReplacementConditions => policy?.ReplacementConditions,
                PolicyFacts.ReplacementExclusions => policy?.ReplacementExclusions,
                PolicyFacts.DefectCause => "cause of the fault",
                _ => policy?.RequiredEvidence,
            };
            if (string.IsNullOrWhiteSpace(text)) return Bad($"The {type} policy snapshot states no {fact.ToLowerInvariant()}: nothing to confirm.");
            if (fact == PolicyFacts.DefectCause && outcome == PolicyFacts.ProductDefect && evidenceIds.Count == 0)
                return Invalid("Name the evidence rows that show a product / manufacturer defect.");
            var now = time.GetUtcNow();
            foreach (var previous in (await data.ListFactConfirmationsAsync(itemId, true, token))
                         .Where(f => f.Status == FactConfirmationStatuses.Current && f.WarrantyType == type && f.PolicySnapshotId == snapshotId && f.Fact == fact))
            {
                previous.Status = FactConfirmationStatuses.Superseded;
                previous.SupersededAt = now;
            }
            await data.SaveChangesAsync(token);   // leaves the one-CURRENT unique index before the new confirmation is inserted
            data.Add(new ServiceItemFactConfirmation
            {
                Id = Guid.NewGuid(), RequestId = requestId, ItemId = itemId, FaultId = faultId, WarrantyType = type, PolicySnapshotId = snapshotId, Fact = fact, Outcome = outcome,
                EvidenceIds = evidenceIds.Count == 0 ? null : string.Join(",", evidenceIds), Reason = reason, ConfirmedByUserId = actorUserId, ConfirmedAt = now,
            });
            await data.SaveChangesAsync(token);   // the new confirmation is read back by the re-evaluation below
            // A decided item keeps its recorded coverage evaluation; only the replacement evaluation follows a replacement fact.
            if (item.Coverage == ItemCoverages.Pending) Store(item, await EvaluateAsync(request, asset, fault, token, item));
            StoreReplacement(item, await EvaluateReplacementAsync(request, item, asset, fault, token));
            item.UpdatedAt = now;
            request.Revision++;
            request.UpdatedAt = now;
            AfterSalesHistory.Record(data, EventSubjects.Request, requestId, eventType, actorUserId,
                $"item {itemId}: {type} {fact} = {outcome} (policy snapshot {snapshotId}; evidence {evidenceIds.Count}); {reason}; evaluation now {item.EligibilityResult}"
                + $"; replacement {item.ReplacementEligibilityResult ?? "-"}", now);
            // The backend decides with the new fact: the coverage of an undecided item, or the replacement path of a device whose off-site repair failed.
            if (item.Coverage == ItemCoverages.Pending && item.Status == ItemStatuses.Open)
                await AutomaticCoverage.RunAsync(data, this, request, actorUserId, now, token);
            foreach (var pickup in pickups.Where(p => p.RepairOutcome == OffSiteRepairOutcomes.NotRepaired))
                await OffSiteEntitlement.ResolveFailedRepairAsync(data, this, request, item, pickup, actorUserId, now, token);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>Re-evaluates a structured item (e.g. a replacement proposed after a failed repair) and stores the result.</summary>
    public async Task<OperationResult<bool>?> ReevaluateAsync(ServiceRequest request, ServiceItem item, CancellationToken token)
    {
        var fault = item.FaultId is { } faultId ? await warranty.FindFaultAsync(faultId, false, token) : null;
        if (fault is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.DiagnosisUnresolved, "The item's fault code is missing.");
        var asset = item.AssetId is { } assetId ? await data.FindAssetAsync(assetId, false, token) : null;
        Store(item, await EvaluateAsync(request, asset, fault, token, item));
        StoreReplacement(item, await EvaluateReplacementAsync(request, item, asset, fault, token));
        return null;
    }

    /// <summary>
    /// The agreed manufacturer commitment of a newly PURCHASED replacement device: the active manufacturer policy of the sold catalog product (same asset type),
    /// snapshotted as REPLACEMENT:{asset} on the installation contract. Null when the product is not tracked equipment of that type or has no active policy
    /// (the warranty then stays unknown: nothing is invented, the old device's remaining warranty is not reused).
    /// </summary>
    public async Task<ContractWarrantyItem?> SnapshotReplacementProductAsync(ServiceRequest request, Guid newAssetId, Guid productId, string assetType, DateTimeOffset now,
        CancellationToken token)
    {
        if (WarrantyCatalogHandlers.AssetScopeOf(await warranty.GetProductTypeAsync(productId, token)) != assetType) return null;
        var policy = await warranty.FindActivePolicyAsync(WarrantyPolicy.KeyFor(WarrantyCategories.Manufacturer, productId), false, token);
        if (policy is null) return null;
        var installation = (await data.GetInstallationAsync(request.ProjectId, token))!;
        var links = await warranty.ListPolicyFaultsAsync([policy.Id], false, token);
        var faults = (await warranty.ListFaultsAsync(links.Select(l => l.FaultId).ToList(), token)).ToDictionary(f => f.Id);
        var catalog = await data.GetCatalogProductsAsync([productId], token);
        var name = catalog.TryGetValue(productId, out var product) ? product.Name : "Replacement device";
        var snapshot = ContractWarrantySchedule.BuildItem(installation.ContractId, ContractWarrantySchedule.ReplacementLineKey(newAssetId), null, productId, null,
            Text.Trim(name, 300)!, null, null, assetType, 1, WarrantyCategories.Manufacturer, policy, links, faults, now);
        warranty.AddContractItem(snapshot);
        return snapshot;
    }

    // ================================================================== repair-workmanship policy (Business V3)

    /// <summary>
    /// Snapshots the ACTIVE repair-workmanship policy for an item about to be quoted or authorized (immutable row REPAIR:{itemId} attached to the installation
    /// contract; an existing snapshot is kept: a re-quotation never changes a commitment). Null result = done; a failure = no active policy (code
    /// <see cref="AfterSalesErrorCodes.RepairPolicyMissing"/>) — the caller decides whether that blocks.
    /// </summary>
    public async Task<OperationResult<bool>?> SnapshotRepairPolicyAsync(ServiceRequest request, ServiceItem item, DateTimeOffset now, CancellationToken token)
    {
        if (item.RepairWarrantySnapshotId is not null) return null;
        var policy = await warranty.FindActivePolicyAsync(WarrantyCategories.RepairWorkmanship, false, token);
        if (policy is null)
            return OperationResult<bool>.Fail(AfterSalesErrorCodes.RepairPolicyMissing,
                "No active repair-workmanship warranty policy exists: an Admin must configure it and a Manager activate it.");
        var installation = (await data.GetInstallationAsync(request.ProjectId, token))!;
        var links = await warranty.ListPolicyFaultsAsync([policy.Id], false, token);
        var faults = (await warranty.ListFaultsAsync(links.Select(l => l.FaultId).ToList(), token)).ToDictionary(f => f.Id);
        var asset = item.AssetId is { } assetId ? await data.FindAssetAsync(assetId, false, token) : null;
        var snapshot = ContractWarrantySchedule.BuildItem(installation.ContractId, ContractWarrantySchedule.RepairLineKey(item.Id), null, asset?.ProductId, null,
            Text.Trim($"Bảo hành sửa chữa: {item.Description}", 300)!, asset?.Manufacturer, asset?.Model, asset?.AssetType, 1, WarrantyCategories.RepairWorkmanship,
            policy, links, faults, now);
        warranty.AddContractItem(snapshot);
        item.RepairWarrantySnapshotId = snapshot.Id;
        return null;
    }

    /// <summary>Starts the item-level repair warranty of a completed V3 item from its snapshot (verified completion report time; restarts on corrective rework).</summary>
    public async Task StartRepairWarrantiesAsync(IEnumerable<ServiceItem> doneItems, DateTimeOffset now, CancellationToken token)
    {
        var withSnapshot = doneItems.Where(i => i.DiagnosisState is not null && i.RepairWarrantySnapshotId is not null).ToList();
        var snapshots = (await warranty.ListContractItemsByIdsAsync(withSnapshot.Select(i => i.RepairWarrantySnapshotId!.Value).ToList(), token)).ToDictionary(s => s.Id);
        foreach (var item in withSnapshot)
        {
            if (!snapshots.TryGetValue(item.RepairWarrantySnapshotId!.Value, out var s) || s.DurationMonths is not { } months) continue;
            item.RepairWarrantyMonths = months;
            item.RepairWarrantyStartsAt = now;
            item.RepairWarrantyEndsAt = AfterSalesRules.AddMonths(now, months, calendar.TimeZone);
        }
    }

    /// <summary>The customer's repair warranties of a request (their own request only).</summary>
    public async Task<OperationResult<IReadOnlyList<RepairWarrantyView>>> CustomerRepairWarrantiesAsync(Guid customerUserId, Guid requestId, CancellationToken cancellationToken)
    {
        var request = await data.FindRequestAsync(requestId, false, cancellationToken);
        if (request is null || request.CustomerUserId != customerUserId)
            return OperationResult<IReadOnlyList<RepairWarrantyView>>.Fail(AfterSalesErrorCodes.RequestNotFound, "Request was not found.");
        return OperationResult<IReadOnlyList<RepairWarrantyView>>.Ok(await RepairWarrantiesAsync(requestId, cancellationToken));
    }

    public async Task<IReadOnlyList<RepairWarrantyView>> RepairWarrantiesAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var items = (await data.ListItemsAsync(requestId, false, cancellationToken)).Where(i => i.RepairWarrantySnapshotId is not null || i.RepairWarrantyEndsAt is not null).ToList();
        var snapshots = (await warranty.ListContractItemsByIdsAsync(items.Where(i => i.RepairWarrantySnapshotId is not null).Select(i => i.RepairWarrantySnapshotId!.Value).ToList(),
            cancellationToken)).ToDictionary(s => s.Id);
        return items.Select(i => new RepairWarrantyView(i.Id, i.AssetId, i.FaultCode, i.Description, i.WorkResult, i.RepairWarrantyMonths, Local(i.RepairWarrantyStartsAt),
            Local(i.RepairWarrantyEndsAt), i.RepairWarrantySnapshotId is { } id && snapshots.TryGetValue(id, out var s) ? CustomerContracts.ContractWarrantyItemView.From(s) : null))
            .ToList();
    }

    /// <summary>Paid warranty-extension terms of this customer's installation that hold this panel unit (same rule as the existing coverage decision).</summary>
    private async Task<IReadOnlyList<ExtensionFact>> ExtensionsAsync(ServiceRequest request, InstalledAsset asset, CancellationToken token)
    {
        var facts = new List<ExtensionFact>();
        foreach (var allocation in await data.ListCoverageAllocationsForAssetAsync(asset.Id, false, token))
        {
            if (allocation.Kind != ServicePackageKinds.WarrantyExtension) continue;
            var s = await data.FindSubscriptionAsync(allocation.SubscriptionId, false, token);
            if (s is { Kind: ServicePackageKinds.WarrantyExtension, CoverageScope: CoverageScopes.Panel, PaidAt: { } paidAt, StartsAt: { } starts, EndsAt: { } ends }
                && s.CustomerUserId == request.CustomerUserId && s.ProjectId == request.ProjectId && paidAt <= request.CreatedAt
                && s.Status is SubscriptionStatuses.Active or SubscriptionStatuses.Expired or SubscriptionStatuses.Paid)
                facts.Add(new ExtensionFact(s.Id, starts, ends));
        }
        return facts;
    }

    private async Task<(ServiceVisit? Visit, ServiceRequest? Request)> OwnedVisitAsync(Guid technicianUserId, Guid visitId, CancellationToken token)
    {
        var visit = await data.FindVisitAsync(visitId, false, token);
        if (visit is null || visit.TechnicianUserId != technicianUserId) return (null, null);
        return (visit, await data.FindRequestAsync(visit.RequestId, false, token));
    }

    private async Task<OperationResult<bool>> RunAsync(Func<CancellationToken, Task<OperationResult<bool>>> change, CancellationToken cancellationToken)
    {
        try
        {
            return await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                var result = await change(token);
                if (!result.Succeeded) return (result, false);
                await data.SaveChangesAsync(token);
                return (result, true);
            }, cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<bool>.Fail(AfterSalesErrorCodes.StaleRevision, "The request changed meanwhile. Reload and try again.");
        }
    }

    private DateTimeOffset? Local(DateTimeOffset? instant) => instant is { } value ? TimeZoneInfo.ConvertTime(value, calendar.TimeZone) : null;

    private static OperationResult<bool> Invalid(string message) => OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, message);
    private static OperationResult<bool> Bad(string message) => OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, message);
}
