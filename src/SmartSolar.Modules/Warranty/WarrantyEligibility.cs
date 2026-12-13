using System.Text.Json;

namespace SmartSolar.Modules.Warranty;

/// <summary>The device a fault was diagnosed on, with its stored warranty dates (computed by the existing activation / acceptance rules).</summary>
public sealed record EligibilityAsset(Guid AssetId, string AssetType, string Status, string? SerialNumber, DateTimeOffset? WarrantyStartsAt,
    DateTimeOffset? WarrantyEndsAt, Guid? ContractWarrantyItemId);

/// <summary>A completed earlier repair with its own item-level repair warranty (null asset = workmanship repair).</summary>
public sealed record PriorRepair(Guid RequestId, Guid ItemId, Guid? AssetId, string? FaultCode, DateTimeOffset StartsAt, DateTimeOffset EndsAt, Guid? PolicySnapshotId,
    [property: System.Text.Json.Serialization.JsonIgnore] ContractWarrantyItem? Snapshot = null, string? CompletedScope = null);

/// <summary>A paid warranty-extension term that held this panel (term dates; the covered faults are the manufacturer snapshot's).</summary>
public sealed record ExtensionFact(Guid SubscriptionId, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary>The request's disaster-protection claim (decided by a Manager; support limits are applied by the quotation, not here).</summary>
public sealed record DisasterFact(Guid ClaimId, string Status, string DisasterType);

public sealed record EligibilityInput(
    DiagnosticFault Fault,
    EligibilityAsset? Asset,
    DateTimeOffset IncidentAt,
    bool HasVisitEvidence,
    ContractWarrantyItem? EquipmentSnapshot,
    ContractWarrantyItem? InstallationSnapshot,
    DateTimeOffset? InstallationWarrantyStartsAt,
    DateTimeOffset? InstallationWarrantyEndsAt,
    bool LegacyRepairWarranty,
    IReadOnlyList<PriorRepair> PriorRepairs,
    IReadOnlyList<ExtensionFact> Extensions,
    DisasterFact? Disaster,
    IReadOnlyList<PolicyFactConfirmation>? Confirmations = null);

/// <summary>
/// A Manager's structured confirmation of one policy fact for one warranty type and policy snapshot of an item (latest current one counts): CONDITIONS
/// (SATISFIED / NOT_SATISFIED), EXCLUSIONS (NOT_APPLICABLE / APPLIES), EVIDENCE (SUFFICIENT / INSUFFICIENT). Recorded with evidence and reason.
/// </summary>
public sealed record PolicyFactConfirmation(string WarrantyType, Guid PolicySnapshotId, string Fact, string Outcome);

public static class PolicyFacts
{
    public const string Conditions = "CONDITIONS";
    public const string Exclusions = "EXCLUSIONS";
    public const string Evidence = "EVIDENCE";
    /// <summary>Free replacement (2026-12-12): the confirmed cause — a product / manufacturer defect or not (never read from free text).</summary>
    public const string DefectCause = "DEFECT_CAUSE";
    /// <summary>Free replacement: the snapshot's replacement conditions (SATISFIED / NOT_SATISFIED).</summary>
    public const string ReplacementConditions = "REPLACE_CONDITIONS";
    /// <summary>Free replacement: the snapshot's replacement exclusions (NOT_APPLICABLE / APPLIES).</summary>
    public const string ReplacementExclusions = "REPLACE_EXCLUSIONS";
    public static readonly IReadOnlyList<string> All = [Conditions, Exclusions, Evidence, DefectCause, ReplacementConditions, ReplacementExclusions];
    /// <summary>Facts that only decide a free replacement (MANUFACTURER snapshot); they may be confirmed after the coverage decision, while the device is off site.</summary>
    public static readonly IReadOnlyList<string> Replacement = [DefectCause, ReplacementConditions, ReplacementExclusions];

    public const string Satisfied = "SATISFIED";
    public const string NotSatisfied = "NOT_SATISFIED";
    public const string NotApplicable = "NOT_APPLICABLE";
    public const string Applies = "APPLIES";
    public const string Sufficient = "SUFFICIENT";
    public const string Insufficient = "INSUFFICIENT";
    public const string ProductDefect = "PRODUCT_DEFECT";
    public const string NotProductDefect = "NOT_PRODUCT_DEFECT";

    /// <summary>The outcomes a fact accepts.</summary>
    public static IReadOnlyList<string> OutcomesOf(string fact) => fact switch
    {
        Conditions => [Satisfied, NotSatisfied],
        Exclusions => [NotApplicable, Applies],
        Evidence => [Sufficient, Insufficient],
        DefectCause => [ProductDefect, NotProductDefect],
        ReplacementConditions => [Satisfied, NotSatisfied],
        ReplacementExclusions => [NotApplicable, Applies],
        _ => [],
    };
}

public sealed record WarrantyCandidate(string WarrantyType, string Result, Guid? PolicySnapshotId, string? PolicyKey, int? PolicyVersion,
    DateTimeOffset? WarrantyStartsAt, DateTimeOffset? WarrantyEndsAt, bool? WithinPeriod, bool? FaultCovered, bool? FaultExcluded, bool? ConditionsSatisfied,
    IReadOnlyList<string> ReasonCodes, string Explanation, IReadOnlyList<string> RemedyScope, IReadOnlyList<string> MissingConditions, string? Conditions,
    string? Exclusions, Guid? SourceId = null);

/// <summary>
/// The backend's warranty evaluation of one diagnosed item (asset + registered fault code). <see cref="Result"/>/<see cref="WarrantyType"/> are the best
/// candidate (ELIGIBLE first, then REQUIRES_REVIEW); every candidate is listed so a client never reconstructs policies itself. A preview is never trusted:
/// the server re-evaluates at submission and at the Manager's decision.
/// </summary>
public sealed record WarrantyEvaluation(Guid? AssetId, Guid FaultId, string FaultCode, string FaultName, string Result, string? WarrantyType, Guid? PolicySnapshotId,
    DateTimeOffset? WarrantyStartsAt, DateTimeOffset? WarrantyEndsAt, bool? WithinPeriod, bool? FaultCovered, bool? ConditionsSatisfied,
    IReadOnlyList<string> ReasonCodes, string Explanation, IReadOnlyList<string> RemedyScope, IReadOnlyList<string> MissingConditions,
    IReadOnlyList<WarrantyCandidate> Candidates, DateTimeOffset IncidentAt, DateTimeOffset EvaluatedAt, bool? ContractHasWarrantySchedule = null)
{
    /// <summary>A historical contract signed before structured warranty: its installation contract has no warranty schedule at all (2026-12-14: the only
    /// case a Manager may decide coverage under the legacy rules). Null on evaluations stored before this field existed (re-evaluate).</summary>
    public bool IsHistoricalContract => ContractHasWarrantySchedule == false;
}

public static class EligibilityResults
{
    public const string Eligible = "ELIGIBLE";
    public const string NotEligible = "NOT_ELIGIBLE";
    public const string RequiresReview = "REQUIRES_REVIEW";
    public static readonly IReadOnlyList<string> All = [Eligible, NotEligible, RequiresReview];
}

public static class EvaluatedWarrantyTypes
{
    public const string Manufacturer = "MANUFACTURER";
    public const string WarrantyExtension = "WARRANTY_EXTENSION";
    public const string InstallationWorkmanship = "INSTALLATION_WORKMANSHIP";
    public const string RepairWorkmanship = "REPAIR_WORKMANSHIP";
    public const string DisasterProtection = "DISASTER_PROTECTION";
    public static readonly IReadOnlyList<string> All = [Manufacturer, WarrantyExtension, InstallationWorkmanship, RepairWorkmanship, DisasterProtection];
}

/// <summary>Machine-readable reasons of an evaluation.</summary>
public static class EligibilityReasons
{
    public const string FaultCovered = "FAULT_COVERED";
    public const string FaultExcluded = "FAULT_EXCLUDED";
    public const string FaultNotCovered = "FAULT_NOT_COVERED";
    public const string WithinPeriod = "WITHIN_WARRANTY_PERIOD";
    public const string Expired = "WARRANTY_EXPIRED";
    public const string NotStarted = "WARRANTY_NOT_STARTED";
    public const string StartNotDetermined = "WARRANTY_START_NOT_DETERMINED";
    public const string SnapshotMissing = "POLICY_SNAPSHOT_MISSING";
    public const string PolicyMissing = "POLICY_MISSING_AT_CONTRACT";
    public const string AssetNotActive = "ASSET_NOT_ACTIVE";
    public const string EvidenceMissing = "REQUIRED_EVIDENCE_MISSING";
    public const string ConditionsToConfirm = "CONDITIONS_TO_CONFIRM";
    public const string ConditionsUnconfirmed = "CONDITIONS_UNCONFIRMED";
    public const string ExclusionsUnconfirmed = "EXCLUSIONS_UNCONFIRMED";
    public const string EvidenceUnconfirmed = "EVIDENCE_UNCONFIRMED";
    public const string ExclusionEstablished = "EXCLUSION_ESTABLISHED";
    public const string ConditionsNotMet = "CONDITIONS_NOT_MET";
    public const string ExtensionInForce = "WARRANTY_EXTENSION_IN_FORCE";
    public const string NoExtension = "NO_WARRANTY_EXTENSION";
    public const string RepairWarrantyInForce = "REPAIR_WARRANTY_IN_FORCE";
    public const string FaultOutsideRepairScope = "FAULT_OUTSIDE_REPAIR_SCOPE";
    public const string LegacyRepairWarranty = "LEGACY_REPAIR_WARRANTY_WITHOUT_SCOPE";
    public const string DisasterClaimApproved = "DISASTER_CLAIM_APPROVED";
    public const string DisasterClaimPending = "DISASTER_CLAIM_PENDING";
    public const string DisasterClaimNotApproved = "DISASTER_CLAIM_NOT_APPROVED";
    public const string NoApplicableWarranty = "NO_APPLICABLE_WARRANTY";
}

/// <summary>
/// Centralised warranty eligibility (pure; no database). Each warranty type is evaluated on its own contractual snapshot and its own dates, at the
/// incident (report) time: never from the mutable catalog, never from the period alone (the fault must be covered and not excluded), and a disaster claim
/// never removes a manufacturer right. Free-text diagnosis never enters the evaluation.
/// </summary>
public static class WarrantyEligibilityEngine
{
    public static WarrantyEvaluation Evaluate(EligibilityInput input, DateTimeOffset now)
    {
        var candidates = new List<WarrantyCandidate>();
        var scopes = input.Fault.Scopes;
        var onDevice = input.Asset is not null && scopes.Contains(input.Asset.AssetType);
        if (onDevice) candidates.Add(Manufacturer(input));
        if (onDevice && input.Asset!.AssetType == FaultScopes.Panel) candidates.Add(Extension(input));
        if (scopes.Contains(FaultScopes.Installation)) candidates.Add(Installation(input));
        if (RepairWorkmanship(input) is { } repair) candidates.Add(repair);
        if (input.Disaster is { } disaster) candidates.Add(Disaster(disaster));

        var best = candidates.FirstOrDefault(c => c.Result == EligibilityResults.Eligible)
            ?? candidates.FirstOrDefault(c => c.Result == EligibilityResults.RequiresReview)
            ?? candidates.FirstOrDefault();
        if (best is null)
            return new WarrantyEvaluation(input.Asset?.AssetId, input.Fault.Id, input.Fault.Code, input.Fault.Name, EligibilityResults.NotEligible, null, null, null, null,
                null, null, null, [EligibilityReasons.NoApplicableWarranty], "No contractual warranty applies to this fault on this equipment.", [], [], candidates,
                input.IncidentAt, now);
        var result = candidates.Any(c => c.Result == EligibilityResults.Eligible) ? EligibilityResults.Eligible
            : candidates.Any(c => c.Result == EligibilityResults.RequiresReview) ? EligibilityResults.RequiresReview
            : EligibilityResults.NotEligible;
        return new WarrantyEvaluation(input.Asset?.AssetId, input.Fault.Id, input.Fault.Code, input.Fault.Name, result, best.WarrantyType, best.PolicySnapshotId,
            best.WarrantyStartsAt, best.WarrantyEndsAt, best.WithinPeriod, best.FaultCovered, best.ConditionsSatisfied, best.ReasonCodes, best.Explanation,
            best.RemedyScope, best.MissingConditions, candidates, input.IncidentAt, now);
    }

    public static IReadOnlyList<SnapshotFault> Faults(ContractWarrantyItem item)
        => JsonSerializer.Deserialize<List<SnapshotFault>>(item.FaultsJson, Json) ?? [];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static WarrantyCandidate Manufacturer(EligibilityInput input)
    {
        var asset = input.Asset!;
        const string type = EvaluatedWarrantyTypes.Manufacturer;
        if (asset.Status != "ACTIVE")
            return Review(type, input.EquipmentSnapshot, [EligibilityReasons.AssetNotActive],
                "The device is not an active installed asset (pending acceptance or replaced): a Manager must review it.");
        return Snapshotted(type, input, input.EquipmentSnapshot, asset.WarrantyStartsAt, asset.WarrantyEndsAt,
            "the manufacturer warranty start is not recorded yet (installation acceptance or manufacturer activation)");
    }

    private static WarrantyCandidate Installation(EligibilityInput input)
        => Snapshotted(EvaluatedWarrantyTypes.InstallationWorkmanship, input, input.InstallationSnapshot, input.InstallationWarrantyStartsAt,
            input.InstallationWarrantyEndsAt, "the installation was not handed over or has no recorded installation warranty");

    /// <summary>Common evaluation of a contractual snapshot: snapshot → dates → fault list → evidence → conditions.</summary>
    private static WarrantyCandidate Snapshotted(string type, EligibilityInput input, ContractWarrantyItem? snapshot, DateTimeOffset? startsAt,
        DateTimeOffset? endsAt, string datesMissing)
    {
        if (snapshot is null)
            return Review(type, null, [EligibilityReasons.SnapshotMissing],
                "No contractual warranty schedule is linked (legacy contract or unlinked device): the commitment is not assumed from the current catalog; a Manager must review it.");
        if (snapshot.Status == ContractWarrantyItemStatuses.PolicyMissing)
            return Review(type, snapshot, [EligibilityReasons.PolicyMissing], "The contract recorded that no warranty policy existed for this line: a Manager must review it.");
        var faults = Faults(snapshot);
        var listed = faults.FirstOrDefault(f => f.FaultId == input.Fault.Id);
        var excluded = listed?.Treatment == FaultTreatments.Excluded;
        var covered = listed?.Treatment == FaultTreatments.Covered;
        bool? within = startsAt is { } s && endsAt is { } e ? input.IncidentAt >= s && input.IncidentAt < e : null;
        var reasons = new List<string>();
        if (within is true) reasons.Add(EligibilityReasons.WithinPeriod);
        else if (within is false) reasons.Add(startsAt > input.IncidentAt ? EligibilityReasons.NotStarted : EligibilityReasons.Expired);
        else reasons.Add(EligibilityReasons.StartNotDetermined);
        reasons.Add(excluded ? EligibilityReasons.FaultExcluded : covered ? EligibilityReasons.FaultCovered : EligibilityReasons.FaultNotCovered);
        var period = within switch
        {
            true => $"within the {snapshot.DurationMonths}-month warranty period ({startsAt:yyyy-MM-dd} → {endsAt:yyyy-MM-dd} UTC)",
            false => $"outside the warranty period ({startsAt:yyyy-MM-dd} → {endsAt:yyyy-MM-dd} UTC)",
            null => $"warranty dates unknown: {datesMissing}",
        };
        var faultText = excluded ? $"{input.Fault.Code} is excluded by the contractual policy"
            : covered ? $"{input.Fault.Code} is a covered fault" : $"{input.Fault.Code} is not a covered fault of the contractual policy";
        var remedy = FaultScopes.Parse(snapshot.RemedyScope);
        if (excluded || !covered || within is false)
            return Candidate(type, EligibilityResults.NotEligible, snapshot, startsAt, endsAt, within, covered, excluded, null, reasons,
                within is true ? $"The device is {period}, but {faultText}." : $"The device is {period}; {faultText}.", [], []);
        var missing = new List<string>();
        if (within is null)
        {
            missing.Add(datesMissing);
            return Candidate(type, EligibilityResults.RequiresReview, snapshot, startsAt, endsAt, within, covered, excluded, null, reasons,
                $"{faultText}; {period}. A Manager must review it.", remedy, missing);
        }
        // Policy facts the fault code alone cannot establish (conditions, non-fault exclusions, required evidence): ELIGIBLE only once each applicable fact is
        // confirmed by a Manager with evidence; an established exclusion or unmet condition is NOT_ELIGIBLE; anything unconfirmed is REQUIRES_REVIEW.
        string? Fact(string fact) => (input.Confirmations ?? []).LastOrDefault(f => f.WarrantyType == type && f.PolicySnapshotId == snapshot.Id && f.Fact == fact)?.Outcome;
        var conditionsText = !string.IsNullOrWhiteSpace(snapshot.Conditions);
        var exclusionsText = !string.IsNullOrWhiteSpace(snapshot.Exclusions);
        var evidenceText = !string.IsNullOrWhiteSpace(snapshot.RequiredEvidence);
        if (exclusionsText && Fact(PolicyFacts.Exclusions) == PolicyFacts.Applies)
        {
            reasons.Add(EligibilityReasons.ExclusionEstablished);
            return Candidate(type, EligibilityResults.NotEligible, snapshot, startsAt, endsAt, within, covered, excluded, false, reasons,
                $"The device is {period} and {faultText}, but a Manager established that a policy exclusion applies ({snapshot.Exclusions}).", [], []);
        }
        if (conditionsText && Fact(PolicyFacts.Conditions) == PolicyFacts.NotSatisfied)
        {
            reasons.Add(EligibilityReasons.ConditionsNotMet);
            return Candidate(type, EligibilityResults.NotEligible, snapshot, startsAt, endsAt, within, covered, excluded, false, reasons,
                $"The device is {period} and {faultText}, but a Manager established that the policy conditions are not met ({snapshot.Conditions}).", [], []);
        }
        if (conditionsText && Fact(PolicyFacts.Conditions) != PolicyFacts.Satisfied)
        {
            reasons.Add(EligibilityReasons.ConditionsUnconfirmed);
            missing.Add($"{PolicyFacts.Conditions}: {snapshot.Conditions}");
        }
        if (exclusionsText && Fact(PolicyFacts.Exclusions) != PolicyFacts.NotApplicable)
        {
            reasons.Add(EligibilityReasons.ExclusionsUnconfirmed);
            missing.Add($"{PolicyFacts.Exclusions}: {snapshot.Exclusions}");
        }
        if (evidenceText && Fact(PolicyFacts.Evidence) != PolicyFacts.Sufficient)
        {
            reasons.Add(input.HasVisitEvidence ? EligibilityReasons.EvidenceUnconfirmed : EligibilityReasons.EvidenceMissing);
            missing.Add($"{PolicyFacts.Evidence}: {snapshot.RequiredEvidence}{(input.HasVisitEvidence ? "" : " (no visit evidence yet)")}");
        }
        if (missing.Count > 0)
            return Candidate(type, EligibilityResults.RequiresReview, snapshot, startsAt, endsAt, within, covered, excluded, null, reasons,
                $"The device is {period} and {faultText}; the policy facts must be confirmed by a Manager with evidence before coverage.", remedy, missing);
        return Candidate(type, EligibilityResults.Eligible, snapshot, startsAt, endsAt, within, covered, excluded, true, reasons,
            $"The device is {period} and {faultText}" + (conditionsText || exclusionsText || evidenceText ? "; the policy facts are confirmed." : "."), remedy, []);
    }

    private static WarrantyCandidate Extension(EligibilityInput input)
    {
        const string type = EvaluatedWarrantyTypes.WarrantyExtension;
        var term = input.Extensions.FirstOrDefault(t => t.StartsAt <= input.IncidentAt && t.EndsAt > input.IncidentAt);
        if (term is null)
            return new WarrantyCandidate(type, EligibilityResults.NotEligible, null, null, null, null, null, false, null, null, null, [EligibilityReasons.NoExtension],
                "No paid warranty extension held this panel at the incident.", [], [], null, null);
        // The extension prolongs the manufacturer commitment: the fault must be covered by the panel's contractual manufacturer policy.
        var manufacturer = Snapshotted(type, input, input.EquipmentSnapshot, term.StartsAt, term.EndsAt, "extension term dates");
        return manufacturer with
        {
            ReasonCodes = [EligibilityReasons.ExtensionInForce, .. manufacturer.ReasonCodes],
            Explanation = $"Warranty extension term {term.StartsAt:yyyy-MM-dd} → {term.EndsAt:yyyy-MM-dd} UTC. {manufacturer.Explanation}",
            SourceId = term.SubscriptionId,
        };
    }

    private static WarrantyCandidate? RepairWorkmanship(EligibilityInput input)
    {
        const string type = EvaluatedWarrantyTypes.RepairWorkmanship;
        var sameTarget = input.PriorRepairs.Where(r => r.AssetId == input.Asset?.AssetId).ToList();
        var inForce = sameTarget.Where(r => r.StartsAt <= input.IncidentAt && r.EndsAt > input.IncidentAt).ToList();
        // Same equipment (or workmanship) AND same fault code AND the repair policy snapshot covers that fault (not excluded) within its own dates and conditions.
        var match = inForce.FirstOrDefault(r => r.FaultCode == input.Fault.Code);
        if (match is not null)
        {
            if (match.Snapshot is null)
                return new WarrantyCandidate(type, EligibilityResults.RequiresReview, null, null, null, match.StartsAt, match.EndsAt, true, null, null, null,
                    [EligibilityReasons.LegacyRepairWarranty], $"Item {match.ItemId} has a repair warranty without a policy snapshot: a Manager reviews its scope.",
                    [], ["the scope of the earlier repair"], null, null, match.ItemId);
            var evaluated = Snapshotted(type, input, match.Snapshot, match.StartsAt, match.EndsAt, "repair warranty dates");
            return evaluated with
            {
                ReasonCodes = [EligibilityReasons.RepairWarrantyInForce, .. evaluated.ReasonCodes],
                Explanation = $"Repair of the same fault under item {match.ItemId} ({match.CompletedScope ?? "completed repair"}). {evaluated.Explanation}",
                SourceId = match.ItemId,
            };
        }
        if (inForce.Count > 0)
            return new WarrantyCandidate(type, EligibilityResults.NotEligible, null, null, null, inForce[0].StartsAt, inForce[0].EndsAt, true, false, null, null,
                [EligibilityReasons.FaultOutsideRepairScope], "A repair warranty is in force for this equipment, but for a different fault.", [], [], null, null, inForce[0].ItemId);
        if (input.LegacyRepairWarranty)
            return new WarrantyCandidate(type, EligibilityResults.RequiresReview, null, null, null, null, null, true, null, null, null,
                [EligibilityReasons.LegacyRepairWarranty], "A paid-repair warranty recorded before item-level scopes covered the installation at the report: a Manager must review its scope.",
                [], ["the scope of the earlier repair"], null, null);
        return null;
    }

    private static WarrantyCandidate Disaster(DisasterFact claim)
    {
        const string type = EvaluatedWarrantyTypes.DisasterProtection;
        return claim.Status switch
        {
            "APPROVED" => new WarrantyCandidate(type, EligibilityResults.Eligible, null, null, null, null, null, null, null, null, null,
                [EligibilityReasons.DisasterClaimApproved], $"The {claim.DisasterType} claim is approved: the repair cost is partly supported within the term's incident and term limits.",
                [], ["coverage of this equipment by the claim's term (checked at the Manager decision)"], null, null, claim.ClaimId),
            "SUBMITTED" or "RECONSIDERATION_REQUESTED" => new WarrantyCandidate(type, EligibilityResults.RequiresReview, null, null, null, null, null, null, null, null, null,
                [EligibilityReasons.DisasterClaimPending], "The disaster-protection claim waits for the Manager's decision.", [], ["Manager claim decision"], null, null, claim.ClaimId),
            _ => new WarrantyCandidate(type, EligibilityResults.NotEligible, null, null, null, null, null, null, null, null, null,
                [EligibilityReasons.DisasterClaimNotApproved], $"The disaster-protection claim is {claim.Status}.", [], [], null, null, claim.ClaimId),
        };
    }

    private static WarrantyCandidate Review(string type, ContractWarrantyItem? snapshot, IReadOnlyList<string> reasons, string explanation)
        => Candidate(type, EligibilityResults.RequiresReview, snapshot, null, null, null, null, null, null, reasons, explanation, [], [explanation]);

    private static WarrantyCandidate Candidate(string type, string result, ContractWarrantyItem? snapshot, DateTimeOffset? startsAt, DateTimeOffset? endsAt, bool? within,
        bool? covered, bool? excluded, bool? conditions, IReadOnlyList<string> reasons, string explanation, IReadOnlyList<string> remedy, IReadOnlyList<string> missing)
        => new(type, result, snapshot?.Id, snapshot?.PolicyKey, snapshot?.PolicyVersion, startsAt, endsAt, within, covered, excluded, conditions, reasons, explanation,
            remedy, missing, snapshot?.Conditions, snapshot?.Exclusions);
}

/// <summary>What a free manufacturer replacement is decided from (loaded by the caller; the engine stays pure).</summary>
/// <param name="DiagnosisClassified">A registered fault code was diagnosed (an unresolved diagnosis never authorizes a free replacement).</param>
/// <param name="ReplacementEndsAt">Computed from the asset's original warranty start and the snapshot's replacement months (<see cref="ContractWarrantySchedule.ReplacementEndsAt"/>).</param>
/// <param name="HasEvidence">The request holds verified visit evidence of the fault.</param>
public sealed record ReplacementEvaluationInput(DiagnosticFault? Fault, bool DiagnosisClassified, Guid? InstallationContractId, EligibilityAsset? Asset,
    ContractWarrantyItem? Snapshot, DateTimeOffset? ReplacementEndsAt, DateTimeOffset IncidentAt, bool HasEvidence, IReadOnlyList<PolicyFactConfirmation> Confirmations);

/// <summary>
/// The backend's free-replacement decision support for one diagnosed device (2026-12-12). ELIGIBLE only when every contractual condition holds; the Manager's
/// approval is still required (and re-evaluated at that moment). Dates are computed from the original warranty start, never stored.
/// </summary>
/// <param name="Basis"><see cref="ReplacementBases"/>: which contractual rule decided it (INDEPENDENT_REPLACEMENT_POLICY or LEGACY_REMEDY_SCOPE).</param>
public sealed record ReplacementEligibility(string Result, IReadOnlyList<string> ReasonCodes, string Explanation, Guid? PolicySnapshotId, int? ReplacementDurationMonths,
    DateTimeOffset? ReplacementStartsAt, DateTimeOffset? ReplacementEndsAt, bool? WithinReplacementPeriod, bool? FaultReplacementEligible, string? ReplacementConditions,
    string? ReplacementExclusions, IReadOnlyList<string> MissingConditions, DateTimeOffset IncidentAt, DateTimeOffset EvaluatedAt,
    string Basis = ReplacementBases.Independent);

/// <summary>The contractual rule a free-replacement evaluation applied.</summary>
public static class ReplacementBases
{
    /// <summary>Snapshot of the INDEPENDENT model: replacement period + replacement-eligible faults + confirmed facts.</summary>
    public const string Independent = "INDEPENDENT_REPLACEMENT_POLICY";
    /// <summary>
    /// Contract signed under the previous rule (legacy snapshot, or a device without snapshot): free replacement when the item is covered by a warranty whose
    /// remedy scope lists REPLACEMENT (unchanged legacy right; the final decision follows the item's coverage).
    /// </summary>
    public const string LegacyRemedyScope = "LEGACY_REMEDY_SCOPE";
}

public static class ReplacementReasons
{
    public const string NotContractDevice = "DEVICE_NOT_IN_CONTRACT_SCHEDULE";
    public const string NotEntitled = "NO_REPLACEMENT_ENTITLEMENT";
    public const string WithinPeriod = "WITHIN_REPLACEMENT_PERIOD";
    public const string Expired = "REPLACEMENT_PERIOD_EXPIRED";
    public const string NotStarted = "REPLACEMENT_PERIOD_NOT_STARTED";
    public const string StartNotDetermined = "WARRANTY_START_NOT_DETERMINED";
    public const string DiagnosisUnresolved = "DIAGNOSIS_UNRESOLVED";
    public const string FaultEligible = "FAULT_REPLACEMENT_ELIGIBLE";
    public const string FaultNotEligible = "FAULT_NOT_REPLACEMENT_ELIGIBLE";
    public const string DefectUnconfirmed = "DEFECT_CAUSE_UNCONFIRMED";
    public const string NotProductDefect = "NOT_PRODUCT_DEFECT";
    public const string ConditionsUnconfirmed = "REPLACEMENT_CONDITIONS_UNCONFIRMED";
    public const string ConditionsNotMet = "REPLACEMENT_CONDITIONS_NOT_MET";
    public const string ExclusionsUnconfirmed = "REPLACEMENT_EXCLUSIONS_UNCONFIRMED";
    public const string ExclusionEstablished = "REPLACEMENT_EXCLUSION_ESTABLISHED";
    public const string EvidenceMissing = "REQUIRED_EVIDENCE_MISSING";
    public const string EvidenceUnconfirmed = "EVIDENCE_UNCONFIRMED";
    public const string EvidenceInsufficient = "EVIDENCE_INSUFFICIENT";
    /// <summary>Legacy contract: the covering warranty's remedy scope lists REPLACEMENT (previous rule).</summary>
    public const string LegacyRemedyIncludesReplacement = "LEGACY_REMEDY_INCLUDES_REPLACEMENT";
    /// <summary>Legacy contract: the remedy scope does not list REPLACEMENT.</summary>
    public const string LegacyRemedyExcludesReplacement = "LEGACY_REMEDY_EXCLUDES_REPLACEMENT";
    /// <summary>Legacy device without contractual snapshot: decided under the previous rule from the item's warranty coverage.</summary>
    public const string LegacyNoSnapshot = "LEGACY_DEVICE_WITHOUT_SNAPSHOT";
    /// <summary>Legacy rule: the warranty coverage decision is still pending.</summary>
    public const string CoverageUndecided = "WARRANTY_COVERAGE_NOT_DECIDED";
}

/// <summary>
/// Free manufacturer replacement eligibility (pure). All of: the device is a contract device with a manufacturer snapshot of this installation's contract;
/// the snapshot grants a replacement period; the incident (report) time is inside [original warranty start, start + replacement months); the diagnosis is
/// classified with a registered fault the snapshot lists as COVERED and replacement-eligible; a Manager confirmed a product / manufacturer defect; the
/// replacement conditions are satisfied and no replacement exclusion applies (when the snapshot states them); evidence is present (and confirmed sufficient
/// when the snapshot requires specific evidence). The warranty period alone, REPLACEMENT in the remedy scope, a failed repair or free text never decide it.
/// </summary>
public static class ReplacementEligibilityEngine
{
    public static ReplacementEligibility Evaluate(ReplacementEvaluationInput input, DateTimeOffset now)
    {
        var snapshot = input.Snapshot;
        var reasons = new List<string>();
        ReplacementEligibility Result(string result, string explanation, bool? within = null, bool? faultEligible = null, IReadOnlyList<string>? missing = null)
            => new(result, reasons, explanation, snapshot?.Id, snapshot?.ReplacementDurationMonths, input.Asset?.WarrantyStartsAt, input.ReplacementEndsAt, within,
                faultEligible, snapshot?.ReplacementConditions, snapshot?.ReplacementExclusions, missing ?? [], input.IncidentAt, now);

        // A device without a contractual snapshot (contract before structured warranty) keeps the previous rule: decided from the item's warranty coverage.
        if (input.Asset is not null && snapshot is null && input.Asset.ContractWarrantyItemId is null)
        {
            reasons.Add(ReplacementReasons.LegacyNoSnapshot);
            return Result(EligibilityResults.RequiresReview,
                "Legacy device without a contractual warranty snapshot: the previous rule applies (a warranty coverage whose remedy includes replacement).")
                with { Basis = ReplacementBases.LegacyRemedyScope };
        }
        if (input.Asset is null || snapshot is null || snapshot.Category != WarrantyCategories.Manufacturer
            || snapshot.Status != ContractWarrantyItemStatuses.Snapshotted || input.InstallationContractId is null || snapshot.ContractId != input.InstallationContractId
            || input.Asset.ContractWarrantyItemId != snapshot.Id)
        {
            reasons.Add(ReplacementReasons.NotContractDevice);
            return Result(EligibilityResults.NotEligible,
                "The device has no manufacturer warranty snapshot of this installation contract: a free replacement is never assumed from the catalog.");
        }
        if (snapshot.ReplacementTermsModel != ReplacementTermsModels.Independent) return Legacy(input, snapshot, now);
        if (snapshot.ReplacementDurationMonths is null)
        {
            reasons.Add(ReplacementReasons.NotEntitled);
            return Result(EligibilityResults.NotEligible, "The contractual manufacturer policy grants no free replacement (no replacement period was agreed).");
        }
        if (!input.DiagnosisClassified || input.Fault is null)
        {
            reasons.Add(ReplacementReasons.DiagnosisUnresolved);
            return Result(EligibilityResults.NotEligible, "The diagnosis is unresolved: a free replacement needs a registered fault code.");
        }
        var listed = WarrantyEligibilityEngine.Faults(snapshot).FirstOrDefault(f => f.FaultId == input.Fault.Id);
        var faultEligible = listed is { Treatment: FaultTreatments.Covered, ReplacementEligible: true };
        bool? within = input.Asset.WarrantyStartsAt is { } start && input.ReplacementEndsAt is { } end ? input.IncidentAt >= start && input.IncidentAt < end : null;
        reasons.Add(within switch
        {
            true => ReplacementReasons.WithinPeriod,
            false => input.Asset.WarrantyStartsAt > input.IncidentAt ? ReplacementReasons.NotStarted : ReplacementReasons.Expired,
            null => ReplacementReasons.StartNotDetermined,
        });
        reasons.Add(faultEligible ? ReplacementReasons.FaultEligible : ReplacementReasons.FaultNotEligible);
        if (!faultEligible)
            return Result(EligibilityResults.NotEligible, $"{input.Fault.Code} is not a replacement-eligible covered fault of the contractual policy.", within, false);
        if (within is false)
            return Result(EligibilityResults.NotEligible,
                $"The incident ({input.IncidentAt:yyyy-MM-dd} UTC) is outside the {snapshot.ReplacementDurationMonths}-month replacement period "
                + $"({input.Asset.WarrantyStartsAt:yyyy-MM-dd} → {input.ReplacementEndsAt:yyyy-MM-dd} UTC), whatever the warranty period.", within, true);

        string? Fact(string fact) => input.Confirmations
            .LastOrDefault(f => f.WarrantyType == EvaluatedWarrantyTypes.Manufacturer && f.PolicySnapshotId == snapshot.Id && f.Fact == fact)?.Outcome;
        var missing = new List<string>();
        if (within is null) missing.Add("the original warranty start is not recorded yet (installation acceptance or manufacturer activation)");
        var defect = Fact(PolicyFacts.DefectCause);
        if (defect == PolicyFacts.NotProductDefect)
        {
            reasons.Add(ReplacementReasons.NotProductDefect);
            return Result(EligibilityResults.NotEligible, "A Manager established that the cause is not a product / manufacturer defect.", within, true);
        }
        if (defect != PolicyFacts.ProductDefect)
        {
            reasons.Add(ReplacementReasons.DefectUnconfirmed);
            missing.Add($"{PolicyFacts.DefectCause}: a Manager confirms, with evidence, that the cause is a product / manufacturer defect");
        }
        if (!string.IsNullOrWhiteSpace(snapshot.ReplacementExclusions))
        {
            var exclusion = Fact(PolicyFacts.ReplacementExclusions);
            if (exclusion == PolicyFacts.Applies)
            {
                reasons.Add(ReplacementReasons.ExclusionEstablished);
                return Result(EligibilityResults.NotEligible, $"A replacement exclusion applies ({snapshot.ReplacementExclusions}).", within, true);
            }
            if (exclusion != PolicyFacts.NotApplicable)
            {
                reasons.Add(ReplacementReasons.ExclusionsUnconfirmed);
                missing.Add($"{PolicyFacts.ReplacementExclusions}: {snapshot.ReplacementExclusions}");
            }
        }
        if (!string.IsNullOrWhiteSpace(snapshot.ReplacementConditions))
        {
            var conditions = Fact(PolicyFacts.ReplacementConditions);
            if (conditions == PolicyFacts.NotSatisfied)
            {
                reasons.Add(ReplacementReasons.ConditionsNotMet);
                return Result(EligibilityResults.NotEligible, $"The replacement conditions are not met ({snapshot.ReplacementConditions}).", within, true);
            }
            if (conditions != PolicyFacts.Satisfied)
            {
                reasons.Add(ReplacementReasons.ConditionsUnconfirmed);
                missing.Add($"{PolicyFacts.ReplacementConditions}: {snapshot.ReplacementConditions}");
            }
        }
        if (!input.HasEvidence)
        {
            reasons.Add(ReplacementReasons.EvidenceMissing);
            missing.Add("visit evidence (photos) of the fault");
        }
        if (!string.IsNullOrWhiteSpace(snapshot.RequiredEvidence))
        {
            var evidence = Fact(PolicyFacts.Evidence);
            if (evidence == PolicyFacts.Insufficient)
            {
                reasons.Add(ReplacementReasons.EvidenceInsufficient);
                return Result(EligibilityResults.NotEligible, $"A Manager found the evidence insufficient ({snapshot.RequiredEvidence}).", within, true);
            }
            if (evidence != PolicyFacts.Sufficient)
            {
                reasons.Add(ReplacementReasons.EvidenceUnconfirmed);
                missing.Add($"{PolicyFacts.Evidence}: {snapshot.RequiredEvidence}");
            }
        }
        if (missing.Count > 0)
            return Result(EligibilityResults.RequiresReview, "The replacement facts must be confirmed by a Manager with evidence before a free replacement.", within, true, missing);
        return Result(EligibilityResults.Eligible,
            $"{input.Fault.Code} is replacement-eligible, the incident is inside the replacement period and every replacement fact is confirmed; a Manager approves the device.",
            within, true);
    }

    /// <summary>
    /// Contract signed under the previous rule (LEGACY_REMEDY_SCOPE snapshot): nothing is invented (no replacement period, no eligible-fault list). The right
    /// is the previous one — the manufacturer warranty covers the fault at the incident and its remedy scope lists REPLACEMENT. This evaluation informs the
    /// Manager; the authoritative legacy decision follows the item's warranty coverage, exactly as before.
    /// </summary>
    private static ReplacementEligibility Legacy(ReplacementEvaluationInput input, ContractWarrantyItem snapshot, DateTimeOffset now)
    {
        var reasons = new List<string>();
        var listed = input.Fault is null ? null : WarrantyEligibilityEngine.Faults(snapshot).FirstOrDefault(f => f.FaultId == input.Fault.Id);
        var covered = listed?.Treatment == FaultTreatments.Covered;
        var remedy = FaultScopes.Parse(snapshot.RemedyScope).Contains(RemedyScopes.Replacement);
        bool? within = input.Asset!.WarrantyStartsAt is { } s && input.Asset.WarrantyEndsAt is { } e ? input.IncidentAt >= s && input.IncidentAt < e : null;
        reasons.Add(remedy ? ReplacementReasons.LegacyRemedyIncludesReplacement : ReplacementReasons.LegacyRemedyExcludesReplacement);
        if (!input.DiagnosisClassified || input.Fault is null) reasons.Add(ReplacementReasons.DiagnosisUnresolved);
        else reasons.Add(covered ? ReplacementReasons.FaultEligible : ReplacementReasons.FaultNotEligible);
        reasons.Add(within switch { true => ReplacementReasons.WithinPeriod, false => ReplacementReasons.Expired, null => ReplacementReasons.StartNotDetermined });
        var result = !remedy || input.Fault is null || !input.DiagnosisClassified || !covered || within is false ? EligibilityResults.NotEligible
            : within is null ? EligibilityResults.RequiresReview
            : EligibilityResults.Eligible;
        var explanation = result switch
        {
            EligibilityResults.Eligible => "Contract under the previous rule: the manufacturer warranty covers the fault and its remedy includes replacement (final once the item is covered by that warranty).",
            EligibilityResults.RequiresReview => "Contract under the previous rule: the warranty start is not recorded yet.",
            _ => remedy ? "Contract under the previous rule: the fault is not covered within the manufacturer warranty period."
                        : "Contract under the previous rule: the manufacturer remedy scope does not include replacement.",
        };
        return new ReplacementEligibility(result, reasons, explanation, snapshot.Id, null, input.Asset.WarrantyStartsAt, input.Asset.WarrantyEndsAt, within,
            covered && remedy, null, null, [], input.IncidentAt, now, ReplacementBases.LegacyRemedyScope);
    }
}
