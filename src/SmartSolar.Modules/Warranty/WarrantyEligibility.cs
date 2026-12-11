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
    public static readonly IReadOnlyList<string> All = [Conditions, Exclusions, Evidence];

    public const string Satisfied = "SATISFIED";
    public const string NotSatisfied = "NOT_SATISFIED";
    public const string NotApplicable = "NOT_APPLICABLE";
    public const string Applies = "APPLIES";
    public const string Sufficient = "SUFFICIENT";
    public const string Insufficient = "INSUFFICIENT";

    /// <summary>The outcomes a fact accepts.</summary>
    public static IReadOnlyList<string> OutcomesOf(string fact) => fact switch
    {
        Conditions => [Satisfied, NotSatisfied],
        Exclusions => [NotApplicable, Applies],
        Evidence => [Sufficient, Insufficient],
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
    IReadOnlyList<WarrantyCandidate> Candidates, DateTimeOffset IncidentAt, DateTimeOffset EvaluatedAt);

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
