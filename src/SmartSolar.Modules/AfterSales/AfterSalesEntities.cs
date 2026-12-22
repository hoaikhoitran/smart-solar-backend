namespace SmartSolar.Modules.AfterSales;

// =====================================================================================================================
// Flow 3 — After-Sales Services. All entities of the module live in this file, grouped by business area:
//   1. Admin configuration   (warranty duration options, service package catalog)
//   2. Purchased packages     (subscriptions with an immutable snapshot)
//   3. Service requests       (faults, one-time paid maintenance, historical periodic maintenance visits; items, visits, evidence, quotations)
//   4. Disaster protection    (claims with reserved / consumed support)
//   5. Sales queue, audit events and in-app notifications
// Money is VND in decimal(18,0); every timestamp is UTC; every period end is EXCLUSIVE.
// =====================================================================================================================

// ------------------------------------------------------------------------------------------------ 1. configuration

/// <summary>
/// A warranty duration the Admin offers: installation warranty (Sales picks one per contract) or paid-repair warranty (Sales picks
/// one per repair quotation). The chosen value is copied into the contract / quotation, so later changes never apply retroactively.
/// </summary>
public sealed class WarrantyOption
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = null!;
    public int Months { get; set; }
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public static class WarrantyOptionKinds
{
    public const string Installation = "INSTALLATION";
    public const string Repair = "REPAIR";
    public static readonly IReadOnlyList<string> All = [Installation, Repair];
}

/// <summary>
/// A sellable package: DISASTER_PROTECTION (repair-cost support for covered disaster types) or WARRANTY_EXTENSION. Periodic MAINTENANCE packages were
/// discontinued on 2026-12-13: their rows stay as the catalog history of earlier purchases (inactive, never sold again). Editing a package affects future
/// purchases only: every purchase stores its own snapshot.
/// </summary>
public sealed class ServicePackage
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public int DurationMonths { get; set; }

    /// <summary>HISTORY ONLY (periodic maintenance discontinued 2026-12-13): plan months of the included visits of a MAINTENANCE package ("6,12").</summary>
    public string? VisitMonths { get; set; }

    /// <summary>DISASTER_PROTECTION: covered disaster types, comma separated ("STORM,FLOOD").</summary>
    public string? CoveredDisasterTypes { get; set; }

    /// <summary>DISASTER_PROTECTION: share of eligible repair cost supported, in percent (0–100).</summary>
    public decimal? CoveragePercent { get; set; }

    public decimal? PerIncidentLimit { get; set; }
    public decimal? TermLimit { get; set; }

    /// <summary>Cover picture shown to customers: an absolute https URL (a hosted picture, or the public address of an uploaded PACKAGE_IMAGE file). Same rules as a product image URL.</summary>
    public string? ImageUrl { get; set; }

    public bool IsActive { get; set; }

    /// <summary>
    /// What <see cref="Price"/> buys (<see cref="PackagePricingUnits"/>): one installation-wide term (PER_INSTALLATION_LEGACY, every package that
    /// existed before 2026-11-25) or one panel unit of a per-panel term (PER_PANEL). Fixed at creation: an existing package is never reinterpreted.
    /// </summary>
    public string PricingUnit { get; set; } = PackagePricingUnits.PerInstallationLegacy;

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Revision { get; set; }
}

/// <summary>How a package price is applied (2026-11-25, per-panel packages).</summary>
public static class PackagePricingUnits
{
    /// <summary>Unit price × number of covered solar panels (bundled with the installation quotation, or retail after handover).</summary>
    public const string PerPanel = "PER_PANEL";
    /// <summary>The historical meaning: one price for one installation-wide term.</summary>
    public const string PerInstallationLegacy = "PER_INSTALLATION_LEGACY";
    public static readonly IReadOnlyList<string> All = [PerPanel, PerInstallationLegacy];
}

/// <summary>What a purchased term protects.</summary>
public static class CoverageScopes
{
    /// <summary>The whole installation (legacy per-installation packages): one term of a kind at any instant per contract.</summary>
    public const string Installation = "INSTALLATION";
    /// <summary>Only the panel units allocated to the term (<see cref="ServiceCoverageAllocation"/>).</summary>
    public const string Panel = "PANEL";
    public static readonly IReadOnlyList<string> All = [Installation, Panel];
}

/// <summary>
/// Units of one real installed panel row (a serialised panel: 1; a lot confirmed by count: up to its quantity) protected by a PANEL-scope term.
/// Never created for a missing, replaced or unverified panel and never moved to another asset: a replacement panel needs a new purchase or an
/// approved decision. The units of one asset held by overlapping terms of one kind never exceed the asset's quantity (checked under the contract lock).
/// </summary>
public sealed class ServiceCoverageAllocation
{
    public Guid Id { get; set; }
    public Guid SubscriptionId { get; set; }
    public Guid ContractId { get; set; }
    public Guid InstalledAssetId { get; set; }
    public string Kind { get; set; } = null!;
    public int UnitCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>
    /// The serial of the covered device when the allocation was created (2026-12-12; null for a whole count-based lot and for allocations made before):
    /// the purchased coverage names the actual device, never an invented serial.
    /// </summary>
    public string? CoveredSerialNumber { get; set; }

    /// <summary>
    /// Business V3: the allocation stopped protecting its asset because the protection moved to the accepted replacement (<see cref="TransferredToAllocationId"/>).
    /// Kept on the ORIGINAL asset as history (claims referencing it still name the original panel); ended allocations never count as active protection.
    /// </summary>
    public DateTimeOffset? EndedAt { get; set; }
    public Guid? TransferredToAllocationId { get; set; }
}

public static class ServicePackageKinds
{
    /// <summary>HISTORY ONLY: periodic maintenance was discontinued on 2026-12-13. Stored packages, purchases and contract snapshots keep the value.</summary>
    public const string Maintenance = "MAINTENANCE";
    public const string DisasterProtection = "DISASTER_PROTECTION";
    public const string WarrantyExtension = "WARRANTY_EXTENSION";

    /// <summary>Every stored value (database checks).</summary>
    public static readonly IReadOnlyList<string> All =
    [
        Maintenance,
        DisasterProtection,
        WarrantyExtension
    ];

    /// <summary>The kinds the Admin may create and customers / technicians may buy.</summary>
    public static readonly IReadOnlyList<string> Sellable = [DisasterProtection, WarrantyExtension];
}

/// <summary>
/// Disaster protection benefit terms (2026-12-18): the package supports eligible REPAIR costs of equipment damaged by a covered disaster, within the registered
/// limits; it never subsidizes the purchase of new replacement equipment (bought through the REPLACEMENT_PURCHASE workflow at full price, with its own contract
/// and warranty). Manufacturer-warranty free replacement is a separate entitlement and is unaffected. The disclosure is added to every disaster package
/// description shown or snapshotted from now on; quotations, contracts and terms already issued, signed or purchased keep their own text and limits.
/// </summary>
public static class DisasterProtectionTerms
{
    public const string Disclosure = CustomerContracts.DisasterProtectionDisclosure.Text;

    /// <summary>Why a replacement is never decided or priced under disaster protection (decision reasons, refusals).</summary>
    public const string ReplacementExclusionReason =
        "Disaster protection supports eligible repair costs only and never subsidizes new replacement equipment: a replacement the customer pays for is bought "
        + "through the REPLACEMENT_PURCHASE workflow (new quotation and contract).";

    /// <summary>The key sentence that must be present in a disaster package description.</summary>
    public const string ReplacementExclusion = CustomerContracts.DisasterProtectionDisclosure.ReplacementExclusion;

    /// <summary>The description with the disclosure appended once (only for DISASTER_PROTECTION), within <paramref name="max"/> characters.</summary>
    public static string? WithDisclosure(string kind, string? description, int max = 2000)
        => CustomerContracts.DisasterProtectionDisclosure.WithDisclosure(kind, description, max);
}

public static class DisasterTypes
{
    public const string Storm = "STORM";
    public const string Flood = "FLOOD";
    public const string Lightning = "LIGHTNING";
    public static readonly IReadOnlyList<string> All = [Storm, Flood, Lightning];
}

// ------------------------------------------------------------------------------------------------ 2. purchased packages

/// <summary>
/// One purchased term of a package for one installation (contract + project). The price and benefits are a snapshot taken at
/// purchase. The term starts when payment is verified AND the installation is handed over (a renewal starts when the previous
/// term ends): <see cref="StartsAt"/>/<see cref="EndsAt"/> stay null until then. Only one term of a kind may cover any instant
/// (PostgreSQL exclusion constraint + application check).
/// </summary>
public sealed class ServiceSubscription
{
    public Guid Id { get; set; }
    public Guid CustomerUserId { get; set; }
    public Guid ContractId { get; set; }

    /// <summary>Null while the installation project does not exist yet (package bought together with the contract).</summary>
    public Guid? ProjectId { get; set; }

    public Guid PackageId { get; set; }
    public string Kind { get; set; } = null!;
    public string Status { get; set; } = null!;

    // ---- snapshot (never changes after purchase)
    public string PackageName { get; set; } = null!;
    public decimal Price { get; set; }
    public int DurationMonths { get; set; }
    public string? VisitMonths { get; set; }
    public string? CoveredDisasterTypes { get; set; }
    public decimal? CoveragePercent { get; set; }
    public decimal? PerIncidentLimit { get; set; }
    public decimal? TermLimit { get; set; }

    /// <summary>INSTALLATION (legacy, default) or PANEL (only the allocated panel units are protected).</summary>
    public string CoverageScope { get; set; } = CoverageScopes.Installation;

    /// <summary>PER_PANEL terms: the price of one panel unit and the number of units; <see cref="Price"/> = unit price × units. Null for legacy terms.</summary>
    public decimal? UnitPrice { get; set; }
    public int? CoveredUnits { get; set; }

    /// <summary>Set when the term was provisioned from a package bundled into the installation contract (paid through its 30/70 installments).</summary>
    public Guid? ContractServicePackageId { get; set; }

    // ---- term
    public DateTimeOffset? StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }

    /// <summary>DISASTER_PROTECTION: incidents before this instant are not covered (waiting period; none for a continuous renewal).</summary>
    public DateTimeOffset? CoverageStartsAt { get; set; }

    /// <summary>The term this one renews (continuous renewal: starts exactly when the previous term ends).</summary>
    public Guid? RenewsSubscriptionId { get; set; }

    // ---- payment
    public Guid? CurrentPaymentAttemptId { get; set; }
    public DateTimeOffset? CheckoutExpiresAt { get; set; }
    public DateTimeOffset? PaidAt { get; set; }
    public DateTimeOffset? ActivatedAt { get; set; }

    // ---- disaster support balance of this term (reserved by issued quotations, consumed at customer acceptance)
    public decimal SupportReserved { get; set; }
    public decimal SupportConsumed { get; set; }

    public DateTimeOffset? CancellationRequestedAt { get; set; }
    public string? CancellationReason { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public DateTimeOffset? ExpiryReminderSentAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Optimistic concurrency token: balance changes, payment and status changes never overwrite each other.</summary>
    public int Revision { get; set; }

    public decimal SupportAvailable => (TermLimit ?? 0) - SupportReserved - SupportConsumed;
}

public static class SubscriptionStatuses
{
    /// <summary>Created at checkout; nothing is granted until PayOS payment is verified.</summary>
    public const string AwaitingPayment = "AWAITING_PAYMENT";

    /// <summary>The checkout expired without a verified payment (a new purchase is needed).</summary>
    public const string CheckoutExpired = "CHECKOUT_EXPIRED";

    /// <summary>Paid; waits for handover and/or its start date.</summary>
    public const string Paid = "PAID";

    public const string Active = "ACTIVE";
    public const string Expired = "EXPIRED";

    /// <summary>Customer asked to cancel before activation; a Manager decides.</summary>
    public const string CancellationRequested = "CANCELLATION_REQUESTED";

    public const string Cancelled = "CANCELLED";

    public static readonly IReadOnlyList<string> All = [AwaitingPayment, CheckoutExpired, Paid, Active, Expired, CancellationRequested, Cancelled];

    /// <summary>States that hold (or will hold) a term: they block overlapping purchases.</summary>
    public static bool HoldsTerm(string status) => status is Paid or Active or CancellationRequested;
}

// ------------------------------------------------------------------------------------------------ 3. service requests

/// <summary>
/// One after-sales job on a handed-over installation, with its own status, visits, quotations, payments and final customer acceptance.
/// Kinds: FAULT (customer-reported problem, possibly a disaster claim) and ONE_TIME_MAINTENANCE (a single paid maintenance). MAINTENANCE (one included
/// visit of a periodic plan) is history only since 2026-12-13. Several requests of one installation may be open at the same time.
/// </summary>
public sealed class ServiceRequest
{
    public Guid Id { get; set; }
    public string RequestNumber { get; set; } = null!;
    public string Kind { get; set; } = null!;
    public string Status { get; set; } = null!;
    public Guid CustomerUserId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid PropertySiteId { get; set; }
    public string Description { get; set; } = null!;
    public Guid? SuspectedAssetId { get; set; }

    /// <summary>The customer's preferred start (maintenance bookings and one-time maintenance); a request, not a confirmed appointment.</summary>
    public DateTimeOffset? PreferredStartsAt { get; set; }

    // ---- warranty facts frozen at submission (the submission time decides eligibility, not internal processing time)
    public DateTimeOffset? InstallationWarrantyEndsAt { get; set; }
    public bool WithinInstallationWarranty { get; set; }

    /// <summary>A previous paid repair whose repair warranty may cover this fault (new request, never a reopened one).</summary>
    public Guid? WarrantySourceRequestId { get; set; }

    public bool WithinRepairWarranty { get; set; }

    // ---- links
    public Guid? OriginRequestId { get; set; }
    public Guid? DuplicateOfRequestId { get; set; }

    // ---- outcome
    public string? Outcome { get; set; }
    public string? CustomerDecisionReason { get; set; }
    public DateTimeOffset? AcceptanceRequestedAt { get; set; }
    public DateTimeOffset? LastAcceptanceReminderAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    // ---- paid-repair warranty of THIS request (starts at the verified repair-completion report)
    public int? RepairWarrantyMonths { get; set; }
    public DateTimeOffset? RepairWarrantyStartsAt { get; set; }
    public DateTimeOffset? RepairWarrantyEndsAt { get; set; }

    // ---- cancellation
    public DateTimeOffset? CancellationRequestedAt { get; set; }
    public string? CancellationReason { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Revision { get; set; }
}

public static class ServiceRequestKinds
{
    public const string Fault = "FAULT";
    /// <summary>HISTORY ONLY: a visit of a periodic maintenance plan (discontinued 2026-12-13). Stored requests keep the value; no new one is created.</summary>
    public const string Maintenance = "MAINTENANCE";
    public const string OneTimeMaintenance = "ONE_TIME_MAINTENANCE";
    public static readonly IReadOnlyList<string> All = [Fault, Maintenance, OneTimeMaintenance];
}

/// <summary>
/// Request lifecycle. A FAULT normally goes SUBMITTED → SCHEDULED (inspection) → IN_PROGRESS → AWAITING_DECISION (diagnosis
/// submitted) → AWAITING_QUOTATION / AWAITING_CUSTOMER (paid items) → READY_FOR_WORK → SCHEDULED (repair) → IN_PROGRESS →
/// PENDING_CUSTOMER_ACCEPTANCE → COMPLETED. A rejection goes to DISPUTED, where a Manager orders rework (REWORK_REQUIRED) or
/// returns it to the customer. Maintenance skips the decision and quotation steps (one-time maintenance has a quotation).
/// </summary>
public static class ServiceRequestStatuses
{
    public const string Submitted = "SUBMITTED";
    public const string Scheduled = "SCHEDULED";
    public const string InProgress = "IN_PROGRESS";
    public const string AwaitingDecision = "AWAITING_DECISION";
    public const string AwaitingQuotation = "AWAITING_QUOTATION";
    public const string AwaitingCustomer = "AWAITING_CUSTOMER";
    public const string ReadyForWork = "READY_FOR_WORK";
    public const string PendingCustomerAcceptance = "PENDING_CUSTOMER_ACCEPTANCE";
    public const string Disputed = "DISPUTED";
    public const string ReworkRequired = "REWORK_REQUIRED";
    public const string Completed = "COMPLETED";

    /// <summary>The visit could not be done (customer absent, maintenance not completed); the visit entitlement is not consumed.</summary>
    public const string NotCompleted = "NOT_COMPLETED";

    public const string Cancelled = "CANCELLED";
    public const string ClosedDuplicate = "CLOSED_DUPLICATE";

    public static readonly IReadOnlyList<string> All =
    [
        Submitted, Scheduled, InProgress, AwaitingDecision, AwaitingQuotation, AwaitingCustomer, ReadyForWork, PendingCustomerAcceptance,
        Disputed, ReworkRequired, Completed, NotCompleted, Cancelled, ClosedDuplicate,
    ];

    public static bool IsFinal(string status) => status is Completed or NotCompleted or Cancelled or ClosedDuplicate;
}

public static class ServiceOutcomes
{
    public const string NoFaultFound = "NO_FAULT_FOUND";
    public const string Repaired = "REPAIRED";
    public const string MaintenanceDone = "MAINTENANCE_DONE";
    public const string CustomerAbsent = "CUSTOMER_ABSENT";
    /// <summary>An off-site repair failed and the customer refused the replacement: the original device was returned unrepaired (never "repaired").</summary>
    public const string ReturnedUnrepaired = "RETURNED_UNREPAIRED";
    /// <summary>
    /// 2026-12-18: nothing of the request was repaired because the customer buys a new device for the damaged one under a NEW contract (on-site replacement
    /// purchase). Never "repaired"; the damaged device stays recorded non-operational until the new installation is accepted.
    /// </summary>
    public const string ReplacementPurchase = "REPLACEMENT_PURCHASE";
}

/// <summary>
/// One diagnosed problem of a request (a request may have several). The technician records it; the Manager sets its coverage;
/// chargeable items go into a Sales quotation that the customer accepts or declines as a whole.
/// </summary>
public sealed class ServiceItem
{
    public Guid Id { get; set; }
    public Guid RequestId { get; set; }
    public Guid? AssetId { get; set; }
    public string Description { get; set; } = null!;
    public string Diagnosis { get; set; } = null!;

    /// <summary>Parts the job needs (free text: part, quantity, model/specification). There is no inventory module.</summary>
    public string? RequiredParts { get; set; }

    public string Coverage { get; set; } = null!;
    public string Status { get; set; } = null!;

    /// <summary>True when found during repair, after the original quotation (it gets a supplementary quotation).</summary>
    public bool IsSupplementary { get; set; }

    public Guid? QuotationId { get; set; }
    public string? CoverageReason { get; set; }

    // ---- equipment (manufacturer) warranty facts of the item's asset, snapshotted when the coverage is decided (history, not live data)
    public int? EquipmentWarrantyMonths { get; set; }
    public string? EquipmentWarrantySource { get; set; }
    /// <summary>Null while the manufacturer-warranty start rule is undecided; MANUFACTURER_WARRANTY coverage requires it (database check).</summary>
    public DateTimeOffset? EquipmentWarrantyEndsAt { get; set; }

    public string? WorkResult { get; set; }
    public string? PartsUsed { get; set; }

    // ---- structured diagnosis (Business V3, 2026-12-11). All null on items recorded before it (free-text diagnosis only, never re-evaluated).
    /// <summary>The registered fault selected by the technician (null while UNRESOLVED; the code is copied for history).</summary>
    public Guid? FaultId { get; set; }
    public string? FaultCode { get; set; }
    public string? ObservedCondition { get; set; }
    public string? DiagnosedCause { get; set; }
    /// <summary><see cref="DiagnosisStates"/>; null for legacy items.</summary>
    public string? DiagnosisState { get; set; }
    /// <summary>The Manager's request for a correction or more evidence (CORRECTION_REQUIRED).</summary>
    public string? DiagnosisReviewNote { get; set; }

    /// <summary>The backend evaluation used for the latest technical decision (re-evaluated at submission, correction and Manager decision).</summary>
    public string? EligibilityResult { get; set; }
    public string? EligibilityWarrantyType { get; set; }
    public Guid? EligibilityPolicySnapshotId { get; set; }
    /// <summary>The full evaluation (candidates, facts, reasons, policy references) as evaluated, JSON.</summary>
    public string? EligibilityJson { get; set; }
    public DateTimeOffset? EligibilityEvaluatedAt { get; set; }
    /// <summary>
    /// Free manufacturer replacement evaluation (2026-12-12, <see cref="Warranty.ReplacementEligibility"/>): re-evaluated at each diagnosis, replacement-fact
    /// confirmation and again when the Manager approves the replacement device. Null for items of other devices / legacy items.
    /// </summary>
    public string? ReplacementEligibilityResult { get; set; }
    public string? ReplacementEligibilityJson { get; set; }
    public DateTimeOffset? ReplacementEligibilityEvaluatedAt { get; set; }

    /// <summary>Technical repair method (<see cref="RepairMethods"/>): proposed by the technician, confirmed by the Manager.</summary>
    public string? RepairMethod { get; set; }
    public Guid? RepairMethodApprovedByUserId { get; set; }
    public DateTimeOffset? RepairMethodApprovedAt { get; set; }
    public Guid? CoverageDecidedByUserId { get; set; }
    public DateTimeOffset? CoverageDecidedAt { get; set; }

    // ---- item-level repair warranty of THIS item's completed paid repair (starts at the verified completion report; never restarts the equipment warranty)
    public int? RepairWarrantyMonths { get; set; }
    public DateTimeOffset? RepairWarrantyStartsAt { get; set; }
    public DateTimeOffset? RepairWarrantyEndsAt { get; set; }
    /// <summary>The earlier item whose repair warranty this item was decided under (REPAIR_WARRANTY coverage).</summary>
    public Guid? RepairWarrantySourceItemId { get; set; }
    /// <summary>
    /// Partial warranty (Business V3): the remedies of the approved method that the item's contractual policy does NOT cover (comma list of REPAIR,
    /// REPLACEMENT, PARTS, LABOR, TRANSPORT), computed by the server at the coverage decision. Non-empty = the item keeps its warranty coverage for the rest,
    /// and only these components are quoted and paid. For the REPLACEMENT method it is LABOR (device replaced free) or REPLACEMENT (the device itself is
    /// payable: a commercial sale through REPLACEMENT_PURCHASE since 2026-12-18, see ItemCoverages.PaysForNewDevice). Null for fully covered, chargeable,
    /// disaster and legacy items.
    /// </summary>
    public string? ChargeableRemedies { get; set; }

    /// <summary>The repair-workmanship policy snapshot (contract_warranty_item REPAIR:{itemId}) this item's repair warranty is committed under.</summary>
    public Guid? RepairWarrantySnapshotId { get; set; }

    public Guid ReportedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public static class ItemCoverages
{
    public const string WarrantyExtension = "WARRANTY_EXTENSION";
    /// <summary>Waiting for the Manager's decision.</summary>
    public const string Pending = "PENDING";

    /// <summary>Free under the installation warranty.</summary>
    public const string InstallationWarranty = "INSTALLATION_WARRANTY";

    /// <summary>Free under the warranty of a previous paid repair.</summary>
    public const string RepairWarranty = "REPAIR_WARRANTY";

    /// <summary>Repair cost partly supported by an approved disaster-protection claim; the customer pays the rest.</summary>
    public const string DisasterProtection = "DISASTER_PROTECTION";

    public const string Chargeable = "CHARGEABLE";

    /// <summary>
    /// Covered by the equipment manufacturer's warranty: a category separate from the installation (workmanship) warranty. Not decidable
    /// yet: the warranty start rule and the claim handling / payer are undecided, so the handler refuses it and the database requires a
    /// computed equipment warranty end.
    /// </summary>
    public const string ManufacturerWarranty = "MANUFACTURER_WARRANTY";

    public static readonly IReadOnlyList<string> All =
    [
        Pending,
        InstallationWarranty,
        RepairWarranty,
        DisasterProtection,
        Chargeable,
        ManufacturerWarranty,
        WarrantyExtension
    ];

    /// <summary>Coverages that need a customer quotation.</summary>
    public static bool NeedsQuotation(string coverage) => coverage is Chargeable or DisasterProtection;

    /// <summary>An item needs a quotation when its coverage does, or when a warranty covers it only partly (uncovered components are payable).</summary>
    public static bool NeedsQuotation(ServiceItem item) => NeedsQuotation(item.Coverage) || !string.IsNullOrEmpty(item.ChargeableRemedies);

    public static IReadOnlyList<string> ChargeableOf(ServiceItem item)
        => string.IsNullOrEmpty(item.ChargeableRemedies) ? [] : item.ChargeableRemedies.Split(',', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// A partial warranty whose policy covers the labor of a REPLACEMENT but not the device itself (chargeable remedy REPLACEMENT, priced as PARTS): the
    /// customer pays for the new device, so it is a commercial sale, not a warranty entitlement (2026-12-18). The other partial state of a REPLACEMENT
    /// (chargeable remedy LABOR: the warranty replaces the device free, the customer pays the labor) stays a warranty replacement.
    /// </summary>
    public static bool PaysForNewDevice(ServiceItem item)
        => item.RepairMethod == RepairMethods.Replacement && ChargeableOf(item).Contains(Warranty.RemedyScopes.Replacement);

    /// <summary>
    /// 2026-12-18: a NEW device the customer pays for — REPLACEMENT method decided CHARGEABLE, or DISASTER_PROTECTION (a historical decision, since disaster
    /// protection never subsidizes new equipment), or a partial warranty that leaves the device payable (<see cref="PaysForNewDevice"/>). It is sold only
    /// through the REPLACEMENT_PURCHASE workflow (independent quotation and new contract), never quoted in the after-sales request. A warranty replacement
    /// (free device, possibly with payable labor) is not a sale.
    /// </summary>
    public static bool IsReplacementSale(ServiceItem item)
        => item.RepairMethod == RepairMethods.Replacement
           && (item.Coverage is Chargeable or DisasterProtection && string.IsNullOrEmpty(item.ChargeableRemedies) || PaysForNewDevice(item));

    /// <summary>
    /// An OPEN item waiting for an after-sales quotation: it needs one and is not a replacement sale. Items already QUOTED / AUTHORIZED / DONE (historical
    /// quotations, paid work) are never affected by the replacement-sale rule.
    /// </summary>
    public static bool AwaitsQuotation(ServiceItem item) => NeedsQuotation(item) && item.Status == ItemStatuses.Open && !IsReplacementSale(item);

    /// <summary>An OPEN replacement sale waiting for the customer's decision on the replacement purchase, offered by the technician during a visit.</summary>
    public static bool AwaitsReplacementPurchase(ServiceItem item) => IsReplacementSale(item) && item.Status == ItemStatuses.Open;
}

/// <summary>
/// A Manager's structured confirmation of a warranty policy fact for a diagnosed item (Business V3): which warranty type and policy snapshot, which fact
/// (CONDITIONS / EXCLUSIONS / EVIDENCE) and outcome, the supporting evidence rows, the reason, who and when. The latest CURRENT confirmation of a fact counts;
/// earlier ones become SUPERSEDED (kept). A changed diagnosis supersedes all of the item's confirmations (they were made for another fault).
/// </summary>
public sealed class ServiceItemFactConfirmation
{
    public Guid Id { get; set; }
    public Guid RequestId { get; set; }
    public Guid ItemId { get; set; }
    public Guid FaultId { get; set; }
    public string WarrantyType { get; set; } = null!;
    public Guid PolicySnapshotId { get; set; }
    public string Fact { get; set; } = null!;
    public string Outcome { get; set; } = null!;
    /// <summary>Comma-separated service_evidence ids of this request the confirmation relies on.</summary>
    public string? EvidenceIds { get; set; }
    public string Reason { get; set; } = null!;
    public Guid ConfirmedByUserId { get; set; }
    public DateTimeOffset ConfirmedAt { get; set; }
    public string Status { get; set; } = FactConfirmationStatuses.Current;
    public DateTimeOffset? SupersededAt { get; set; }
}

public static class FactConfirmationStatuses
{
    public const string Current = "CURRENT";
    public const string Superseded = "SUPERSEDED";
    public static readonly IReadOnlyList<string> All = [Current, Superseded];
}

/// <summary>Structured diagnosis state of an item.</summary>
public static class DiagnosisStates
{
    /// <summary>A registered, applicable fault code was selected and evaluated.</summary>
    public const string Classified = "CLASSIFIED";
    /// <summary>The fault is not in the catalog: observations recorded, Manager classifies, Admin registers the code; nothing is decided or quoted meanwhile.</summary>
    public const string Unresolved = "UNRESOLVED";
    /// <summary>The Manager asked for a corrected fault code or more evidence; nothing is decided or quoted meanwhile.</summary>
    public const string CorrectionRequired = "CORRECTION_REQUIRED";
    public static readonly IReadOnlyList<string> All = [Classified, Unresolved, CorrectionRequired];

    public static bool BlocksDecision(string? state) => state is Unresolved or CorrectionRequired;
}

public static class RepairMethods
{
    public const string OnSite = "ON_SITE";
    public const string OffSite = "OFF_SITE";
    public const string Replacement = "REPLACEMENT";
    public static readonly IReadOnlyList<string> All = [OnSite, OffSite, Replacement];
}

public static class ItemStatuses
{
    public const string Open = "OPEN";
    public const string Quoted = "QUOTED";

    /// <summary>Free, or quoted and paid / accepted: the technician may do the work.</summary>
    public const string Authorized = "AUTHORIZED";

    public const string Declined = "DECLINED";
    public const string Done = "DONE";
    public static readonly IReadOnlyList<string> All = [Open, Quoted, Authorized, Declined, Done];
}

/// <summary>
/// One technician visit (inspection, repair, maintenance or rework). The technician and interval live in an
/// <c>installation_assignment</c> row with <c>service_visit_id</c> set, so every technician commitment shares the existing overlap
/// constraint, locks and busy-interval checks.
/// </summary>
public sealed class ServiceVisit
{
    public Guid Id { get; set; }
    public Guid RequestId { get; set; }
    public string Purpose { get; set; } = null!;
    public string Status { get; set; } = null!;
    public Guid? TechnicianUserId { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }

    /// <summary>SmartSolar's reason when it had to move a valid customer booking (company-caused reschedule).</summary>
    public string? CompanyRescheduleReason { get; set; }

    /// <summary>The Manager proposed another time than the customer's preferred one: the customer confirms it before the visit.</summary>
    public bool CustomerConfirmationRequired { get; set; }

    public DateTimeOffset? CustomerConfirmedAt { get; set; }

    public DateTimeOffset? StartedAt { get; set; }
    public string? Report { get; set; }

    /// <summary>Server time of the completion report (also the start of a paid-repair warranty).</summary>
    public DateTimeOffset? ReportedAt { get; set; }

    /// <summary>A problem the technician noticed during maintenance (the customer decides whether to open a fault request).</summary>
    public string? FindingNote { get; set; }

    public Guid AssignedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public static class VisitPurposes
{
    public const string Inspection = "INSPECTION";
    public const string Repair = "REPAIR";
    public const string Maintenance = "MAINTENANCE";
    public const string Rework = "REWORK";
    public static readonly IReadOnlyList<string> All = [Inspection, Repair, Maintenance, Rework];
}

public static class VisitStatuses
{
    public const string Scheduled = "SCHEDULED";
    public const string InProgress = "IN_PROGRESS";
    public const string Reported = "REPORTED";
    public const string CustomerAbsent = "CUSTOMER_ABSENT";
    public const string Declined = "DECLINED";
    public const string Cancelled = "CANCELLED";
    public static readonly IReadOnlyList<string> All = [Scheduled, InProgress, Reported, CustomerAbsent, Declined, Cancelled];

    public static bool IsOpen(string status) => status is Scheduled or InProgress;

    /// <summary>
    /// The technician reported the diagnosis but stayed on site, waiting for the coverage decision (and payment) to repair during the
    /// same visit. The visit and its reserved technician interval stay open.
    /// </summary>
    public static bool IsWaitingOnSite(ServiceVisit visit)
        => visit.Purpose == VisitPurposes.Inspection && visit.Status == InProgress && visit.Report is not null;
}

/// <summary>A verified SERVICE_EVIDENCE photo of a visit, or a customer's photo of a fault / rejection. Each file is used once.</summary>
public sealed class ServiceEvidence
{
    public Guid Id { get; set; }
    public Guid RequestId { get; set; }
    public Guid? VisitId { get; set; }
    public Guid FileId { get; set; }
    public string? Caption { get; set; }
    public Guid AddedByUserId { get; set; }
    public DateTimeOffset AddedAt { get; set; }
}

/// <summary>
/// A Sales quotation for the chargeable items of a request (or for a one-time maintenance). Issued quotations are immutable;
/// a change is a new version that supersedes the previous unpaid one. A supplementary quotation covers items found later and
/// never changes an earlier paid one. The customer pays <see cref="CustomerAmount"/> through PayOS before the work starts.
/// </summary>
public sealed class ServiceQuotation
{
    public Guid Id { get; set; }
    public Guid RequestId { get; set; }
    public int Version { get; set; }
    public bool IsSupplementary { get; set; }
    public Guid? SupersedesQuotationId { get; set; }
    public string Status { get; set; } = null!;
    /// <summary>The user who issued this version: the Sales owner of the queue task, or (since 2026-11-18) the assigned technician (see <see cref="IssuedByRole"/>).</summary>
    public Guid SalesUserId { get; set; }

    /// <summary>Who priced and issued it (<see cref="QuotationIssuers"/>). TECHNICIAN quotations are priced from the catalog by the backend.</summary>
    public string IssuedByRole { get; set; } = QuotationIssuers.Sales;

    /// <summary>
    /// Lines as JSON: [{ itemId, description, partsAmount, laborAmount, transportAmount, coveredRemedies, chargeableRemedies }]; TECHNICIAN quotations add
    /// <c>components</c>: the snapshot of each priced component (productId, sku, name, productType, unit, unitPrice, quantity, amount, kind PARTS / LABOR /
    /// TRANSPORT, source CATALOG or CUSTOM) at the time of issue. Since 2026-12-18 a CUSTOM component is LABOR or TRANSPORT (older versions may hold CUSTOM
    /// PARTS) and SALES versions carry no parts amount unless re-pricing a historical one.
    /// </summary>
    public string LinesJson { get; set; } = null!;

    public decimal PartsAmount { get; set; }
    public decimal LaborAmount { get; set; }
    /// <summary>Identifiable transport charges (Business V3; 0 for every earlier quotation). TotalAmount = parts + labor + transport.</summary>
    public decimal TransportAmount { get; set; }
    public decimal TotalAmount { get; set; }

    /// <summary>Part of the total supported by disaster protection (reserved on the claim and subscription while open).</summary>
    public decimal DisasterSupportAmount { get; set; }

    public decimal CustomerAmount { get; set; }
    public Guid? DisasterClaimId { get; set; }
    public int? RepairWarrantyMonths { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset IssuedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public DateTimeOffset? RejectedAt { get; set; }
    public DateTimeOffset? PaidAt { get; set; }
    public Guid? CurrentPaymentAttemptId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Revision { get; set; }
}

public static class QuotationIssuers
{
    public const string Sales = "SALES";
    public const string Technician = "TECHNICIAN";
    public static readonly IReadOnlyList<string> All = [Sales, Technician];
}

public static class QuotationStatuses
{
    public const string Issued = "ISSUED";

    /// <summary>Accepted, payment pending (or nothing to pay).</summary>
    public const string Accepted = "ACCEPTED";

    public const string Paid = "PAID";
    public const string Rejected = "REJECTED";
    public const string Superseded = "SUPERSEDED";
    public const string Expired = "EXPIRED";

    /// <summary>The request was cancelled before the paid work (nothing is refunded by the application).</summary>
    public const string Cancelled = "CANCELLED";

    public static readonly IReadOnlyList<string> All = [Issued, Accepted, Paid, Rejected, Superseded, Expired, Cancelled];

    public static bool IsOpen(string status) => status is Issued or Accepted;
}

// ------------------------------------------------------------------------------------------------ 4. disaster protection

/// <summary>
/// A disaster-protection claim of a FAULT request, tied for good to the subscription term that covered the incident (also after
/// that term expires or is renewed). Support is reserved when a quotation with covered items is issued and consumed at customer
/// acceptance; reserved + consumed never exceeds the per-incident limit (check constraint) nor the term limit.
/// </summary>
public sealed class DisasterClaim
{
    public Guid Id { get; set; }
    public Guid RequestId { get; set; }
    public Guid? SubscriptionId { get; set; }

    /// <summary>PANEL-scope term: the allocation of the damaged panel (the request's suspected asset) that the claim is assessed under.</summary>
    public Guid? CoverageAllocationId { get; set; }

    public string DisasterType { get; set; } = null!;
    public DateTimeOffset IncidentOccurredAt { get; set; }
    public string Status { get; set; } = null!;

    /// <summary>Why the claim cannot be processed (no covering term, type not covered, waiting period), or the Manager's reason.</summary>
    public string? DecisionReason { get; set; }

    public Guid? DecidedByUserId { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>The customer may ask once for reconsideration with additional evidence.</summary>
    public DateTimeOffset? ReconsiderationRequestedAt { get; set; }

    public string? ReconsiderationNote { get; set; }
    public string? FirstDecisionReason { get; set; }

    // ---- snapshot of the covering term's benefits
    public decimal CoveragePercent { get; set; }
    public decimal PerIncidentLimit { get; set; }

    public decimal SupportReserved { get; set; }
    public decimal SupportConsumed { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Revision { get; set; }
}

public static class ClaimStatuses
{
    /// <summary>No active term covered the incident (or the type, or the waiting period): it cannot be approved.</summary>
    public const string NotEligible = "NOT_ELIGIBLE";

    public const string Submitted = "SUBMITTED";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string ReconsiderationRequested = "RECONSIDERATION_REQUESTED";
    public static readonly IReadOnlyList<string> All = [NotEligible, Submitted, Approved, Rejected, ReconsiderationRequested];
}

// ------------------------------------------------------------------------------------------------ 5. sales, refund history, audit

/// <summary>
/// Shared Sales work queue item. Every active Sales user sees OPEN tasks; the first to claim owns it (revision-checked). A Manager
/// may assign an open task or reassign one with a reason (history in <see cref="AfterSalesEvent"/>). No employee SLA timers.
/// </summary>
public sealed class SalesTask
{
    public Guid Id { get; set; }
    public string TaskType { get; set; } = null!;
    public string Status { get; set; } = null!;
    public Guid? RequestId { get; set; }
    public Guid CustomerUserId { get; set; }
    public Guid? AssignedSalesUserId { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? Outcome { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Revision { get; set; }
}

public static class SalesTaskTypes
{
    public const string RepairQuotation = "REPAIR_QUOTATION";
    public const string MaintenanceQuotation = "MAINTENANCE_QUOTATION";
    /// <summary>HISTORY ONLY: follow-up of an unbooked periodic maintenance visit (discontinued 2026-12-13).</summary>
    public const string MaintenanceFollowUp = "MAINTENANCE_FOLLOW_UP";
    public const string AcceptanceFollowUp = "ACCEPTANCE_FOLLOW_UP";
    public static readonly IReadOnlyList<string> All = [RepairQuotation, MaintenanceQuotation, MaintenanceFollowUp, AcceptanceFollowUp];
}

public static class SalesTaskStatuses
{
    public const string Open = "OPEN";
    public const string Claimed = "CLAIMED";
    public const string InProgress = "IN_PROGRESS";
    public const string Done = "DONE";
    public const string Cancelled = "CANCELLED";
    public static readonly IReadOnlyList<string> All = [Open, Claimed, InProgress, Done, Cancelled];

    public static bool IsOpen(string status) => status is Open or Claimed or InProgress;
}

public static class FollowUpOutcomes
{
    public const string Booked = "BOOKED";
    public const string WillBookLater = "WILL_BOOK_LATER";
    public const string Declined = "DECLINED";
    public const string Unreachable = "UNREACHABLE";
    public static readonly IReadOnlyList<string> All = [Booked, WillBookLater, Declined, Unreachable];
}

/// <summary>
/// Audit trail of the module: request and subscription transitions, decisions, reassignments, configuration changes and
/// equipment corrections (old and new values in <see cref="Detail"/>). Never updated or deleted.
/// </summary>
public sealed class AfterSalesEvent
{
    public Guid Id { get; set; }
    public string SubjectType { get; set; } = null!;
    public Guid SubjectId { get; set; }
    public string EventType { get; set; } = null!;
    public Guid? ActorUserId { get; set; }
    public string? Detail { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public static class EventSubjects
{
    public const string Request = "REQUEST";
    public const string Subscription = "SUBSCRIPTION";
    public const string Package = "PACKAGE";
    public const string WarrantyOption = "WARRANTY_OPTION";
    public const string SalesTask = "SALES_TASK";
    /// <summary>Money received but not applied (<see cref="Payments.UnappliedPayment"/>). Older history rows use the subject "REFUND".</summary>
    public const string UnappliedPayment = "UNAPPLIED_PAYMENT";
    public const string Asset = "ASSET";
    /// <summary>An on-site survey report (onsite_survey_report.id): the replacement-purchase compatibility confirmation (2026-12-19).</summary>
    public const string SurveyReport = "SURVEY_REPORT";
    public const string Claim = "CLAIM";
    /// <summary>A per-panel package bundled into an installation contract (contract_service_package).</summary>
    public const string BundledPackage = "BUNDLED_PACKAGE";
}

/// <summary>An in-app notification (customer or staff). Delivery channels other than the app are out of scope.</summary>
public sealed class AfterSalesNotification
{
    public Guid Id { get; set; }
    public Guid RecipientUserId { get; set; }
    public string Type { get; set; } = null!;
    public string Message { get; set; } = null!;
    public Guid? RequestId { get; set; }
    public Guid? SubscriptionId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}

public static class AfterSalesErrorCodes
{
    public const string ProjectNotFound = "AFTER_SALES_PROJECT_NOT_FOUND";
    public const string NotHandedOver = "AFTER_SALES_NOT_HANDED_OVER";
    /// <summary>MANUFACTURER_WARRANTY cannot be decided until its start rule and claim handling are approved (409).</summary>
    public const string ManufacturerWarrantyPolicyPending = "AFTER_SALES_MANUFACTURER_WARRANTY_POLICY_PENDING";
    /// <summary>The asset's warranty duration is not verified catalog data (legacy or none): no dates are derived from it (409).</summary>
    public const string WarrantySourceUnverified = "AFTER_SALES_WARRANTY_SOURCE_UNVERIFIED";
    /// <summary>The activation date is already recorded; changing it is not a defined process (409).</summary>
    public const string WarrantyActivationRecorded = "AFTER_SALES_WARRANTY_ACTIVATION_RECORDED";
    public const string RequestNotFound = "SERVICE_REQUEST_NOT_FOUND";
    public const string ItemNotFound = "SERVICE_ITEM_NOT_FOUND";
    public const string VisitNotFound = "SERVICE_VISIT_NOT_FOUND";
    public const string EvidenceNotFound = "SERVICE_EVIDENCE_NOT_FOUND";
    public const string QuotationNotFound = "SERVICE_QUOTATION_NOT_FOUND";
    public const string PackageNotFound = "SERVICE_PACKAGE_NOT_FOUND";
    public const string BundledPackageNotFound = "BUNDLED_PACKAGE_NOT_FOUND";
    public const string SubscriptionNotFound = "SERVICE_SUBSCRIPTION_NOT_FOUND";
    public const string TaskNotFound = "SALES_TASK_NOT_FOUND";
    public const string AssetNotFound = "AFTER_SALES_ASSET_NOT_FOUND";
    public const string OptionNotFound = "WARRANTY_OPTION_NOT_FOUND";
    public const string NotificationNotFound = "NOTIFICATION_NOT_FOUND";

    public const string ValidationFailed = "AFTER_SALES_VALIDATION_FAILED";
    public const string InvalidState = "AFTER_SALES_INVALID_STATE";
    public const string StaleRevision = "AFTER_SALES_STALE_REVISION";
    public const string ReasonRequired = "AFTER_SALES_REASON_REQUIRED";
    public const string PaymentRequired = "AFTER_SALES_PAYMENT_REQUIRED";
    /// <summary>
    /// Cancelling paid work or a paid package would owe the customer money, and refunds are not handled in this system: the operation is refused
    /// until a business decision defines what happens to the money (409). Unpaid work can still be cancelled.
    /// </summary>
    public const string PaidCancellationUnsupported = "AFTER_SALES_PAID_CANCELLATION_UNSUPPORTED";
    public const string QuotationExpired = "SERVICE_QUOTATION_EXPIRED";
    /// <summary>A technician quotation is decided on site and recorded by the technician; the customer does not accept / reject it in the app (409).</summary>
    public const string DecidedOnSite = "SERVICE_QUOTATION_DECIDED_ON_SITE";
    /// <summary>A product of a technician quotation is not an active, VND-priced catalog product (409).</summary>
    public const string ProductUnavailable = "SERVICE_QUOTATION_PRODUCT_UNAVAILABLE";
    /// <summary>A product of a technician quotation has no catalog price: an Admin must price it before it can be quoted (409).</summary>
    public const string PriceMissing = "SERVICE_QUOTATION_PRICE_MISSING";
    public const string BookingTooSoon = "MAINTENANCE_BOOKING_TOO_SOON";
    public const string ChangeTooLate = "AFTER_SALES_CHANGE_TOO_LATE";
    public const string TermOverlap = "SERVICE_SUBSCRIPTION_OVERLAP";
    /// <summary>A per-panel purchase names panels that are not active installed panels of the installation, or more units than a row has (400).</summary>
    public const string PanelSelectionInvalid = "SERVICE_PANEL_SELECTION_VALIDATION_FAILED";
    /// <summary>The package's pricing unit does not fit the request (per-panel fields for a legacy package, or a per-panel package without panels) (400).</summary>
    public const string PricingUnitMismatch = "SERVICE_PACKAGE_PRICING_UNIT_VALIDATION_FAILED";
    public const string PackageInactive = "SERVICE_PACKAGE_INACTIVE";
    public const string SupportLimitReached = "DISASTER_SUPPORT_LIMIT_REACHED";
    public const string ClaimNotApproved = "DISASTER_CLAIM_NOT_APPROVED";
    public const string ReconsiderationUsed = "DISASTER_RECONSIDERATION_USED";
    public const string DuplicateSerial = "AFTER_SALES_DUPLICATE_SERIAL";
    public const string TechnicianConflict = "AFTER_SALES_TECHNICIAN_UNAVAILABLE";
    public const string CrossZoneAuthorizationRequired = "CROSS_ZONE_AUTHORIZATION_REQUIRED";
    public const string AlreadyClaimed = "SALES_TASK_ALREADY_CLAIMED";
    public const string EvidenceRequired = "AFTER_SALES_EVIDENCE_REQUIRED";
    public const string RepairTimeInsufficient = "AFTER_SALES_REPAIR_TIME_INSUFFICIENT";
    public const string PartsUnavailable = "AFTER_SALES_PARTS_UNAVAILABLE";

    // ---- paid replacement purchase as a new contract (2026-12-13)
    /// <summary>The device's replacement was already bought (previous chargeable flow) or is being bought (409).</summary>
    public const string ReplacementPurchaseExists = "AFTER_SALES_REPLACEMENT_PURCHASE_EXISTS";
    /// <summary>Internal: a concurrent request opened the purchase first (the caller re-reads it).</summary>
    public const string ReplacementPurchaseRace = "AFTER_SALES_REPLACEMENT_PURCHASE_RACE";
    /// <summary>
    /// Replacement purchase (2026-12-21): the original installation's survey cannot be reused for this replacement (missing, incomplete, not feasible, or a
    /// structural / electrical / configuration change is needed); <c>details.reasons</c> says why. Nothing is opened: the replacement needs a new
    /// installation survey (the customer submits a survey request), never a bypassed one (409).
    /// </summary>
    public const string ReplacementSurveyRequired = "AFTER_SALES_REPLACEMENT_SURVEY_REQUIRED";
    /// <summary>On-site replacement purchase (2026-12-18): the device's damaged condition was not recorded on this visit yet.</summary>
    public const string DamageNotRecorded = "AFTER_SALES_DAMAGE_NOT_RECORDED";
    /// <summary>The diagnosed item's proposed method is a repair (ON_SITE / OFF_SITE): the existing repair workflow applies, nothing is sold.</summary>
    public const string RepairPossible = "AFTER_SALES_REPAIR_POSSIBLE";
    /// <summary>The automatic warranty / disaster entitlement of the item is not decided yet (missing facts, pending claim, legacy decision).</summary>
    public const string EntitlementUnresolved = "AFTER_SALES_ENTITLEMENT_UNRESOLVED";
    /// <summary>A warranty covers the item (free replacement through the existing warranty workflow): never sold.</summary>
    public const string FreeReplacementApplicable = "AFTER_SALES_FREE_REPLACEMENT_APPLICABLE";
    /// <summary>
    /// DEPRECATED (2026-12-18, no longer returned): disaster protection used to keep a replacement in the after-sales item with the claim's support. It never
    /// subsidizes new equipment now; the value stays known to clients.
    /// </summary>
    public const string DisasterProtectionApplicable = "AFTER_SALES_DISASTER_PROTECTION_APPLICABLE";
    /// <summary>Disaster protection supports repair costs only: a REPLACEMENT (new device) is never decided DISASTER_PROTECTION (2026-12-18).</summary>
    public const string DisasterReplacementExcluded = "AFTER_SALES_DISASTER_REPLACEMENT_EXCLUDED";
    /// <summary>
    /// A new device the customer pays for is sold only through the REPLACEMENT_PURCHASE workflow (new quotation, new contract), never through an after-sales
    /// quotation, a coverage decision or a whole-device quotation component (2026-12-18).
    /// </summary>
    public const string ReplacementRequiresPurchase = "AFTER_SALES_REPLACEMENT_REQUIRES_PURCHASE";
    /// <summary>2026-12-18: a Sales (free-amount) quotation priced parts; parts are priced only from the catalog by the technician (classified by product type).</summary>
    public const string PartsRequireCatalogPricing = "AFTER_SALES_PARTS_REQUIRE_CATALOG_PRICING";
    /// <summary>Retired: a replacement the customer buys is a new contract (Flow 2), not a chargeable after-sales item (410 on the old route).</summary>
    public const string ChargeableReplacementRetired = "AFTER_SALES_CHARGEABLE_REPLACEMENT_RETIRED";

    // ---- customer-controlled equipment return (2026-12-12), all 409
    /// <summary>The device to return is not at SmartSolar yet (no ready-for-return).</summary>
    public const string ReturnNotReady = "AFTER_SALES_RETURN_NOT_READY";
    /// <summary>The device already has an active return booking (or a visit is already scheduled for it).</summary>
    public const string ReturnAlreadyBooked = "AFTER_SALES_RETURN_ALREADY_BOOKED";
    /// <summary>The visit would only return off-site devices that the customer has not booked yet.</summary>
    public const string ReturnNotBooked = "AFTER_SALES_RETURN_NOT_BOOKED";
    /// <summary>A device returned unrepaired needs the customer's receipt confirmation (not an acceptance of repaired work).</summary>
    public const string ReturnReceiptRequired = "AFTER_SALES_RETURN_RECEIPT_REQUIRED";

    // ---- off-site warranty and repair, after-hours visits (2026-12-08)
    public const string PickupReceiptNotFound = "EQUIPMENT_PICKUP_RECEIPT_NOT_FOUND";
    public const string PickupItemNotFound = "EQUIPMENT_PICKUP_ITEM_NOT_FOUND";
    /// <summary>The device is already in an active off-site repair (409).</summary>
    public const string EquipmentAlreadyOffSite = "AFTER_SALES_EQUIPMENT_ALREADY_OFF_SITE";
    /// <summary>A device of the request (or this asset) is still off site, or its pickup is not acknowledged: the step must wait (409).</summary>
    public const string EquipmentOffSite = "AFTER_SALES_EQUIPMENT_OFF_SITE";
    /// <summary>Only a registered serialised device (one asset = one serial) can be picked up (409).</summary>
    public const string AssetNotSerialised = "AFTER_SALES_ASSET_NOT_SERIALISED";
    /// <summary>The returned device's serial is neither the original nor the Manager-approved replacement (409, recorded in the history).</summary>
    public const string SerialMismatch = "AFTER_SALES_SERIAL_MISMATCH";
    /// <summary>The customer has not acknowledged the pickup receipt yet (409).</summary>
    public const string PickupAcknowledgementRequired = "AFTER_SALES_PICKUP_ACKNOWLEDGEMENT_REQUIRED";
    /// <summary>A replacement of a device whose item is not warranty-covered: the funding is not defined, nothing is approved or charged (409).</summary>
    public const string ReplacementFundingUnresolved = "AFTER_SALES_REPLACEMENT_FUNDING_UNRESOLVED";
    /// <summary>The unit cannot be identified from that lot: not a count-based row of this installation, or no unidentified unit left (409).</summary>
    public const string LotIdentificationInvalid = "AFTER_SALES_LOT_IDENTIFICATION_INVALID";

    // ---- structured diagnosis and coverage (Business V3, 2026-12-11)
    /// <summary>An item's diagnosis is unresolved or waits for a correction: no coverage decision or quotation until it is classified (409).</summary>
    public const string DiagnosisUnresolved = "AFTER_SALES_DIAGNOSIS_UNRESOLVED";
    /// <summary>The chosen coverage is not supported by the contractual evaluation (fault excluded / not covered / outside the period) (409).</summary>
    public const string CoverageNotSupported = "AFTER_SALES_COVERAGE_NOT_SUPPORTED";
    /// <summary>The technical repair method (off-site, replacement) is not approved by a Manager for this device (409).</summary>
    public const string RepairMethodNotApproved = "AFTER_SALES_REPAIR_METHOD_NOT_APPROVED";
    /// <summary>
    /// A structured REPLACEMENT item was reported done without a replacement of its device (2026-12-22): none submitted in the report, none registered
    /// under the request, and no repaired off-site return. Nothing is changed; <c>details.items</c> lists <c>itemId</c>, <c>assetId</c> and <c>serialNumber</c>.
    /// </summary>
    public const string ReplacementDeviceRequired = "AFTER_SALES_REPLACEMENT_DEVICE_REQUIRED";
    /// <summary>The warranty evaluation is REQUIRES_REVIEW: the missing data (evidence, warranty start…) must be supplied and the item re-evaluated before any decision (409).</summary>
    public const string EvaluationFactsMissing = "AFTER_SALES_EVALUATION_FACTS_MISSING";
    /// <summary>No active repair-workmanship policy exists: an Admin configures it and a Manager activates it before repair warranties are committed (409).</summary>
    public const string RepairPolicyMissing = "AFTER_SALES_REPAIR_POLICY_MISSING";
    /// <summary>
    /// The policy does not cover the core remedy of the approved method (REPAIR / REPLACEMENT) although it covers the fault: what is covered cannot be determined,
    /// so neither free coverage nor charging is decided (409).
    /// </summary>
    public const string PartialRemedyUndetermined = "AFTER_SALES_PARTIAL_REMEDY_UNDETERMINED";
    /// <summary>A quotation prices a component the item's warranty covers (409).</summary>
    public const string CoveredComponentCharged = "AFTER_SALES_COVERED_COMPONENT_CHARGED";
    /// <summary>The actor does not hold the role this decision belongs to (403).</summary>
    public const string RoleNotAuthorized = "FORBIDDEN";
    /// <summary>
    /// 2026-12-14: a structured item with a contractual snapshot is decided by the backend from the technician's facts; a Manager coverage decision is only
    /// for legacy records (no snapshot / unstructured items) (409).
    /// </summary>
    public const string CoverageDecidedAutomatically = "AFTER_SALES_COVERAGE_DECIDED_AUTOMATICALLY";
    /// <summary>The free-replacement entitlement was finalized when the failed repair was recorded: its facts no longer change (409).</summary>
    public const string ReplacementEntitlementFinalized = "AFTER_SALES_REPLACEMENT_ENTITLEMENT_FINALIZED";
    /// <summary>The replacement product is not the same type of equipment as the replaced device, or not the catalog product typed (409).</summary>
    public const string ReplacementProductIncompatible = "AFTER_SALES_REPLACEMENT_PRODUCT_INCOMPATIBLE";
    /// <summary>A free replacement is the original device's catalog product, which cannot be identified (no product on the asset) or is no longer in the
    /// catalog: blocked and reported, never substituted (409; details.reason ORIGINAL_PRODUCT_UNKNOWN / ORIGINAL_PRODUCT_UNAVAILABLE).</summary>
    public const string ReplacementProductBlocked = "AFTER_SALES_REPLACEMENT_PRODUCT_BLOCKED";
}
