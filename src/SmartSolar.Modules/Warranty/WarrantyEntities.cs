namespace SmartSolar.Modules.Warranty;

// =====================================================================================================================
// Structured warranty (Business V3, 2026-12-11):
//   1. Diagnostic fault catalog   — registered fault codes a technician must choose from (no OTHER / UNKNOWN option).
//   2. Warranty policies           — versioned, immutable once active; which faults are covered / excluded and the remedy scope.
//   3. Contract warranty schedule  — the policy copied into the contract per equipment line (+ installation workmanship), so the
//                                     contractual commitment never depends on the mutable catalog.
// Nothing here is seeded: Admin enters faults and policies from the product documentation or company policy.
// =====================================================================================================================

/// <summary>
/// A registered diagnostic fault. The code is stable and never reused or renamed; a fault referenced by history is never deleted, only
/// deactivated (inactive codes stay readable on historical diagnoses and snapshots but cannot be selected for a new diagnosis).
/// </summary>
public sealed class DiagnosticFault
{
    public Guid Id { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string? Description { get; set; }

    /// <summary>Comma-separated <see cref="FaultScopes"/>: the asset types (and/or INSTALLATION workmanship) the code applies to. Fixed at creation.</summary>
    public string AppliesTo { get; set; } = null!;

    /// <summary>Diagnostic conditions or causes the technician must establish before selecting the code (guidance, never an eligibility input).</summary>
    public string? DiagnosticConditions { get; set; }

    public bool IsActive { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Revision { get; set; }

    public IReadOnlyList<string> Scopes => FaultScopes.Parse(AppliesTo);
}

/// <summary>What a fault applies to: an installed asset type, or the installation workmanship (wiring, connectors, mounting…).</summary>
public static class FaultScopes
{
    public const string Panel = "PANEL";
    public const string Inverter = "INVERTER";
    public const string Battery = "BATTERY";
    public const string Meter = "METER";
    public const string Installation = "INSTALLATION";
    public static readonly IReadOnlyList<string> All = [Panel, Inverter, Battery, Meter, Installation];

    public static IReadOnlyList<string> Parse(string? value)
        => (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>The asset types a fault scope stands for (installation asset types).</summary>
    public static bool IsAssetScope(string scope) => scope is Panel or Inverter or Battery or Meter;
}

/// <summary>
/// One version of a warranty policy. DRAFT versions are edited by Admin; a Manager activates a draft after validating its technical definition, which
/// retires the previous ACTIVE version of the same <see cref="PolicyKey"/>. ACTIVE and RETIRED versions are never changed: a change is a new version.
/// </summary>
public sealed class WarrantyPolicy
{
    public Guid Id { get; set; }

    /// <summary>Server-derived family key: <c>PRODUCT:{productId}</c> for a manufacturer policy, else the category (one family per service warranty).</summary>
    public string PolicyKey { get; set; } = null!;

    public int Version { get; set; }
    public string Category { get; set; } = null!;
    public Guid? ProductId { get; set; }
    public string Provider { get; set; } = null!;

    /// <summary>The warrantor's name (manufacturer, or SmartSolar for its own workmanship warranties).</summary>
    public string? ProviderName { get; set; }

    public int DurationMonths { get; set; }
    public string StartRule { get; set; } = null!;

    /// <summary>Applicable causes and conditions (e.g. "normal use, installed per manufacturer manual").</summary>
    public string? Conditions { get; set; }

    /// <summary>Excluded causes and conditions beyond the excluded fault codes (e.g. "impact, fire, unauthorised modification").</summary>
    public string? Exclusions { get; set; }

    /// <summary>Evidence a claim needs (e.g. "photo of serial label and damage"). When set, a diagnosis without visit evidence is REQUIRES_REVIEW.</summary>
    public string? RequiredEvidence { get; set; }

    /// <summary>Comma-separated <see cref="RemedyScopes"/>: what the warranty actually pays for.</summary>
    public string RemedyScope { get; set; } = null!;

    /// <summary>Where the terms come from (document name, version, URL…): the policy is never invented.</summary>
    public string? SourceReference { get; set; }

    /// <summary>
    /// How this version grants a free replacement (<see cref="ReplacementTermsModels"/>). Versions that existed before 2026-12-12 are
    /// <see cref="ReplacementTermsModels.LegacyRemedyScope"/> (REPLACEMENT in the remedy scope, the previous rule); every version created or edited since is
    /// <see cref="ReplacementTermsModels.Independent"/>.
    /// </summary>
    public string ReplacementTermsModel { get; set; } = ReplacementTermsModels.Independent;

    /// <summary>
    /// INDEPENDENT model only: the free manufacturer replacement period, independent of <see cref="DurationMonths"/> (2026-12-12), in months from the same
    /// warranty start (never persisted as dates). Null under the INDEPENDENT model = the policy intentionally grants no free replacement. MANUFACTURER only.
    /// </summary>
    public int? ReplacementDurationMonths { get; set; }

    /// <summary>Conditions the manufacturer sets for a free replacement (informative; a recorded inspection fact that they are not met makes it NOT_ELIGIBLE).</summary>
    public string? ReplacementConditions { get; set; }

    /// <summary>Exclusions of the free replacement (informative; a recorded inspection fact that one applies makes it NOT_ELIGIBLE).</summary>
    public string? ReplacementExclusions { get; set; }

    public string Status { get; set; } = null!;
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? ActivatedByUserId { get; set; }
    public DateTimeOffset? ActivatedAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
    public int Revision { get; set; }

    public static string KeyFor(string category, Guid? productId)
        => category == WarrantyCategories.Manufacturer ? $"PRODUCT:{productId}" : category;
}

/// <summary>A fault listed by a policy version: COVERED or EXCLUDED (a fault not listed is not covered).</summary>
public sealed class WarrantyPolicyFault
{
    public Guid Id { get; set; }
    public Guid PolicyId { get; set; }
    public Guid FaultId { get; set; }
    public string Treatment { get; set; } = null!;

    /// <summary>A COVERED fault the manufacturer replaces (instead of repairing) within the replacement period. Never true for an EXCLUDED fault.</summary>
    public bool ReplacementEligible { get; set; }
}

public static class FaultTreatments
{
    public const string Covered = "COVERED";
    public const string Excluded = "EXCLUDED";
    public static readonly IReadOnlyList<string> All = [Covered, Excluded];
}

/// <summary>Warranty categories kept apart (warranty extension and disaster protection are purchased packages, not policies).</summary>
public static class WarrantyCategories
{
    public const string Manufacturer = "MANUFACTURER";
    public const string InstallationWorkmanship = "INSTALLATION_WORKMANSHIP";
    public const string RepairWorkmanship = "REPAIR_WORKMANSHIP";
    public static readonly IReadOnlyList<string> All = [Manufacturer, InstallationWorkmanship, RepairWorkmanship];
}

public static class WarrantyProviders
{
    public const string Manufacturer = "MANUFACTURER";
    public const string SmartSolar = "SMARTSOLAR";
    public static readonly IReadOnlyList<string> All = [Manufacturer, SmartSolar];
}

/// <summary>
/// When the warranty starts. The dates themselves keep the existing rules: equipment warranty at the installation acceptance (or a recorded manufacturer
/// activation), installation warranty at handover, repair warranty at the verified repair completion.
/// </summary>
public static class WarrantyStartRules
{
    public const string InstallationAcceptance = "INSTALLATION_ACCEPTANCE";
    public const string ManufacturerActivation = "MANUFACTURER_ACTIVATION";
    public const string Handover = "HANDOVER";
    public const string RepairCompletion = "REPAIR_COMPLETION";
    public static readonly IReadOnlyList<string> All = [InstallationAcceptance, ManufacturerActivation, Handover, RepairCompletion];
}

/// <summary>What a covered fault entitles the customer to (a covered fault does not imply every cost is covered).</summary>
public static class RemedyScopes
{
    public const string Repair = "REPAIR";
    public const string Replacement = "REPLACEMENT";
    public const string Parts = "PARTS";
    public const string Labor = "LABOR";
    public const string Transport = "TRANSPORT";
    public static readonly IReadOnlyList<string> All = [Repair, Replacement, Parts, Labor, Transport];
}

public static class WarrantyPolicyStatuses
{
    public const string Draft = "DRAFT";
    public const string Active = "ACTIVE";
    public const string Retired = "RETIRED";
    public static readonly IReadOnlyList<string> All = [Draft, Active, Retired];
}

/// <summary>
/// The warranty commitment of one contract line (or of the installation workmanship), copied from the active policy version when the contract is
/// prepared and frozen once the Manager approved it (immutable after signing). <see cref="Status"/> POLICY_MISSING says explicitly that no policy existed:
/// nothing is assumed. Legacy contracts have no rows at all (shown as "no warranty schedule", never filled from the current catalog).
/// </summary>
public sealed class ContractWarrantyItem
{
    public Guid Id { get; set; }
    public Guid ContractId { get; set; }

    /// <summary><c>LINE:{n}</c> for a quotation line, <c>INSTALLATION</c> for the workmanship warranty (unique per contract).</summary>
    public string LineKey { get; set; } = null!;

    public int? LineNumber { get; set; }
    public Guid? ProductId { get; set; }
    public string? Sku { get; set; }
    public string Name { get; set; } = null!;
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? ProductType { get; set; }
    public decimal Quantity { get; set; }
    public string Category { get; set; } = null!;
    public string Status { get; set; } = null!;

    // ---- the policy version copied (all null when POLICY_MISSING)
    public Guid? PolicyId { get; set; }
    public string? PolicyKey { get; set; }
    public int? PolicyVersion { get; set; }
    public string? Provider { get; set; }
    public string? ProviderName { get; set; }
    public int? DurationMonths { get; set; }
    public string? StartRule { get; set; }
    public string? Conditions { get; set; }
    public string? Exclusions { get; set; }
    public string? RequiredEvidence { get; set; }
    public string? RemedyScope { get; set; }
    public string? SourceReference { get; set; }

    // ---- free replacement terms copied from the same policy version; never back-filled from the catalog.
    /// <summary>
    /// Copied from the policy version. <see cref="ReplacementTermsModels.LegacyRemedyScope"/> (every snapshot taken before 2026-12-12, and snapshots of
    /// policy versions that existed then): the free-replacement right is the previous contractual rule (REPLACEMENT in <see cref="RemedyScope"/> of the
    /// covering warranty). <see cref="ReplacementTermsModels.Independent"/>: only <see cref="ReplacementDurationMonths"/> and replacement-eligible faults
    /// grant it; a null duration means "intentionally no free replacement".
    /// </summary>
    public string ReplacementTermsModel { get; set; } = ReplacementTermsModels.Independent;
    public int? ReplacementDurationMonths { get; set; }
    public string? ReplacementConditions { get; set; }
    public string? ReplacementExclusions { get; set; }

    /// <summary>JSON array of <see cref="SnapshotFault"/>: every covered and excluded fault with the code, name and description of that time.</summary>
    public string FaultsJson { get; set; } = "[]";

    public DateTimeOffset CreatedAt { get; set; }
}

/// <param name="ReplacementEligible">Copied from the policy-fault link; false in snapshots taken before replacement terms existed (nothing is inferred).</param>
public sealed record SnapshotFault(Guid FaultId, string Code, string Name, string? Description, string Treatment, bool ReplacementEligible = false);

/// <summary>How a policy version / contract snapshot grants a free manufacturer replacement.</summary>
public static class ReplacementTermsModels
{
    /// <summary>Before 2026-12-12: free replacement when the covering warranty's remedy scope lists REPLACEMENT (kept for every contract signed under it).</summary>
    public const string LegacyRemedyScope = "LEGACY_REMEDY_SCOPE";
    /// <summary>Since 2026-12-12: an explicit replacement period from the original warranty start and replacement-eligible faults (none = no free replacement).</summary>
    public const string Independent = "INDEPENDENT";
    public static readonly IReadOnlyList<string> All = [LegacyRemedyScope, Independent];
}

public static class ContractWarrantyItemStatuses
{
    public const string Snapshotted = "SNAPSHOTTED";
    public const string PolicyMissing = "POLICY_MISSING";
    public static readonly IReadOnlyList<string> All = [Snapshotted, PolicyMissing];
}

public static class WarrantyErrorCodes
{
    public const string FaultNotFound = "DIAGNOSTIC_FAULT_NOT_FOUND";
    public const string PolicyNotFound = "WARRANTY_POLICY_NOT_FOUND";
    public const string ValidationFailed = "WARRANTY_VALIDATION_FAILED";
    public const string FaultCodeExists = "DIAGNOSTIC_FAULT_CODE_EXISTS";
    /// <summary>A catch-all code (OTHER, UNKNOWN…) is never a registered fault (400).</summary>
    public const string CatchAllFaultCode = "DIAGNOSTIC_FAULT_CATCH_ALL_VALIDATION_FAILED";
    /// <summary>The fault code is not registered, inactive, or does not apply to the selected asset (400).</summary>
    public const string FaultNotApplicable = "DIAGNOSTIC_FAULT_NOT_APPLICABLE_VALIDATION_FAILED";
    /// <summary>Active and retired versions are immutable: create a new version (409).</summary>
    public const string PolicyImmutable = "WARRANTY_POLICY_IMMUTABLE";
    public const string StaleRevision = "WARRANTY_STALE_REVISION";
    public const string InvalidState = "WARRANTY_INVALID_STATE";
    public const string ReplacementNotEligible = "WARRANTY_REPLACEMENT_NOT_ELIGIBLE";
}
