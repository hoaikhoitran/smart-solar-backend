namespace SmartSolar.Modules.AfterSales;

// ------------------------------------------------------------------------------------------------ off-site warranty and repair (2026-12-08)

/// <summary>
/// Electronic equipment pickup receipt: a technician takes registered, serialised devices of a FAULT request away from the customer's site for
/// repair or warranty processing at the company workshop, the manufacturer or a service center. It lists ONLY the affected devices (their
/// original identity and serial are snapshotted on <see cref="EquipmentPickupItem"/>), the destination, the technician's and the customer's
/// acknowledgments. Pickup never transfers ownership and the receipt is never deleted: after the customer's acknowledgment its pickup facts are
/// read-only; only the off-site progress (reference, expected return) is added, with an audit event.
/// </summary>
public sealed class EquipmentPickupReceipt
{
    public Guid Id { get; set; }
    public string ReceiptNumber { get; set; } = null!;
    public Guid RequestId { get; set; }

    /// <summary>The repair (or rework) visit during which the equipment was taken: its technician took it. Customer, installation and site are the
    /// request's (not copied: no redundant foreign keys).</summary>
    public Guid VisitId { get; set; }

    /// <summary>WARRANTY when every item is covered by a warranty, otherwise REPAIR (derived from the Manager's coverage decisions, never typed).</summary>
    public string Purpose { get; set; } = null!;

    public string DestinationType { get; set; } = null!;
    public string DestinationName { get; set; } = null!;
    public string? ManufacturerReference { get; set; }
    public DateTimeOffset? ExpectedReturnAt { get; set; }
    public string? Notes { get; set; }

    public string Status { get; set; } = null!;

    /// <summary>Server time of the pickup, also the technician's acknowledgment.</summary>
    public DateTimeOffset PickedUpAt { get; set; }

    public DateTimeOffset TechnicianAcknowledgedAt { get; set; }
    public DateTimeOffset? CustomerAcknowledgedAt { get; set; }
    public string? CustomerAcknowledgementNote { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public string? CancellationReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Revision { get; set; }
}

/// <summary>
/// One device on a pickup receipt. <see cref="OriginalSerialNumber"/> (with manufacturer and model) is a snapshot taken from the registered asset at
/// pickup and is never changed: the returned device is verified against it, or against the Manager-approved manufacturer replacement. At most one
/// UNDER_REPAIR item per asset (partial unique index): the same physical device cannot be in two active off-site repairs.
/// </summary>
public sealed class EquipmentPickupItem
{
    public Guid Id { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid AssetId { get; set; }

    /// <summary>The authorized diagnosed item this device is repaired for (its coverage decides warranty vs chargeable; location never does).</summary>
    public Guid ServiceItemId { get; set; }

    public string OriginalManufacturer { get; set; } = null!;
    public string OriginalModel { get; set; } = null!;
    public string OriginalSerialNumber { get; set; } = null!;
    public string PhysicalCondition { get; set; } = null!;
    public string ReportedFault { get; set; } = null!;
    public Guid EquipmentPhotoEvidenceId { get; set; }
    public Guid SerialLabelEvidenceId { get; set; }

    /// <summary>UNDER_REPAIR (off site, the single additional business state), RETURNED, REPLACED or CANCELLED (receipt cancelled before acknowledgment).</summary>
    public string Status { get; set; } = null!;

    // ---- off-site progress (Manager): details, not workflow states
    public string? RepairOutcome { get; set; }
    public DateTimeOffset? ReceivedBackAt { get; set; }
    public string? ProgressNote { get; set; }

    // ---- unsuccessful repair. Until 2026-12-12 NOT_REPAIRED started a replacement automatically; since then it is only recorded (free replacement needs its own
    // eligibility and a Manager's approval; otherwise a chargeable replacement or an unrepaired return).
    /// <summary>History only: when an earlier NOT_REPAIRED started the (retired) automatic replacement handling. No longer written.</summary>
    public DateTimeOffset? ReplacementRequiredAt { get; set; }

    /// <summary>The manufacturer's / workshop's evidence that the repair failed (a SERVICE_EVIDENCE row of the request).</summary>
    public Guid? OutcomeEvidenceId { get; set; }

    /// <summary>What happened to the original device (e.g. retained by the manufacturer under RMA …), as recorded with the evidence.</summary>
    public string? OriginalDisposition { get; set; }

    // ---- manufacturer replacement approved by a Manager (all set together)
    public string? ReplacementManufacturer { get; set; }
    public string? ReplacementModel { get; set; }
    public string? ReplacementSerialNumber { get; set; }
    public string? ReplacementSpecifications { get; set; }
    public string? ReplacementReason { get; set; }
    public Guid? ReplacementEvidenceId { get; set; }
    public Guid? ReplacementApprovedByUserId { get; set; }
    public DateTimeOffset? ReplacementApprovedAt { get; set; }

    // ---- return verified on site by the technician (reinstallation)
    public string? ReturnedSerialNumber { get; set; }
    public Guid? ReturnVisitId { get; set; }
    public Guid? ReturnPhotoEvidenceId { get; set; }
    public Guid? ReturnSerialLabelEvidenceId { get; set; }
    public Guid? ReturnedByUserId { get; set; }
    public DateTimeOffset? ReinstalledAt { get; set; }

    /// <summary>The new asset registered for a verified manufacturer replacement (PENDING_ACCEPTANCE until the customer accepts the request).</summary>
    public Guid? ReplacementAssetId { get; set; }

    // ---- failed off-site repair resolution (Business V3, 2026-12-11)
    /// <summary><see cref="ReplacementFundings"/>: WARRANTY (contractual replacement, no charge, remaining warranty kept) or PURCHASED (quoted and paid).</summary>
    public string? ReplacementFunding { get; set; }
    /// <summary>The supplementary REPLACEMENT item a Manager proposed when the replacement is not contractually covered (quoted, agreed and paid first).</summary>
    public Guid? ReplacementServiceItemId { get; set; }
    /// <summary>PURCHASED replacement: the catalog product and its manufacturer-policy snapshot (REPLACEMENT:{asset}); null = no agreed commitment found.</summary>
    public Guid? ReplacementProductId { get; set; }
    /// <summary>The customer refused the replacement: a Manager authorized the return of the original, unrepaired device (never recorded as repaired).</summary>
    public DateTimeOffset? UnrepairedReturnAuthorizedAt { get; set; }
    public Guid? UnrepairedReturnAuthorizedByUserId { get; set; }
    public string? UnrepairedReturnReason { get; set; }
    /// <summary>The customer's acknowledgment that the device was handed back (any return).</summary>
    public DateTimeOffset? ReturnAcknowledgedAt { get; set; }
    public string? ReturnAcknowledgementNote { get; set; }
    /// <summary>UNRESOLVED_PAID_REPAIR: a paid repair failed. A record only: nothing is refunded, kept or credited by the application; any financial settlement
    /// with the customer happens outside the system. The other values are history of the retired refund rule (before 2026-12-12).</summary>
    public string? FinancialResolutionStatus { get; set; }

    // ---- customer-controlled return (2026-12-12)
    /// <summary>The device to return (repaired original, approved replacement or unrepaired original) is physically at SmartSolar: the customer may book.</summary>
    public DateTimeOffset? ReturnReadyAt { get; set; }
    /// <summary>The customer booked the return appointment (preferred time); a staff member schedules the visit with the existing dispatch.</summary>
    public DateTimeOffset? ReturnBookedAt { get; set; }
    /// <summary>One return appointment: every device the customer booked together carries the same id (one visit returns them all).</summary>
    public Guid? ReturnBookingId { get; set; }
    public DateTimeOffset? ReturnPreferredStartsAt { get; set; }
    /// <summary>When the technician handed the device back on site (any return; <see cref="ReinstalledAt"/> only for a reinstalled working device).</summary>
    public DateTimeOffset? HandedBackAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public static class PickupReceiptStatuses
{
    /// <summary>Created by the technician; the equipment leaves only after the customer's acknowledgment.</summary>
    public const string PendingAcknowledgement = "PENDING_ACKNOWLEDGEMENT";
    public const string Confirmed = "CONFIRMED";
    /// <summary>Withdrawn before the customer's acknowledgment (nothing left the site).</summary>
    public const string Cancelled = "CANCELLED";
    public static readonly IReadOnlyList<string> All = [PendingAcknowledgement, Confirmed, Cancelled];
}

public static class PickupItemStatuses
{
    /// <summary>Off site for repair or warranty processing (customer label Đang bảo hành / Đang sửa chữa from the item's coverage).</summary>
    public const string UnderRepair = "UNDER_REPAIR";
    /// <summary>The original device came back (serial verified) and was reinstalled.</summary>
    public const string Returned = "RETURNED";
    /// <summary>The Manager-approved manufacturer replacement was verified and installed; the original asset stays as history.</summary>
    public const string Replaced = "REPLACED";
    public const string Cancelled = "CANCELLED";
    public static readonly IReadOnlyList<string> All = [UnderRepair, Returned, Replaced, Cancelled];
}

public static class PickupPurposes
{
    public const string Warranty = "WARRANTY";
    public const string Repair = "REPAIR";
    public static readonly IReadOnlyList<string> All = [Warranty, Repair];
}

public static class RepairDestinations
{
    public const string CompanyWorkshop = "COMPANY_WORKSHOP";
    public const string Manufacturer = "MANUFACTURER";
    public const string ServiceCenter = "SERVICE_CENTER";
    public static readonly IReadOnlyList<string> All = [CompanyWorkshop, Manufacturer, ServiceCenter];
}

public static class OffSiteRepairOutcomes
{
    public const string Repaired = "REPAIRED";
    /// <summary>Set only by the Manager's replacement approval.</summary>
    public const string ReplacedByManufacturer = "REPLACED_BY_MANUFACTURER";
    /// <summary>
    /// The repair failed (recorded with evidence). Nothing follows automatically (2026-12-12): a Manager approves a free replacement only when the device is
    /// eligible (<see cref="Warranty.ReplacementEligibilityEngine"/>), otherwise proposes a chargeable replacement or authorizes the unrepaired return.
    /// </summary>
    public const string NotRepaired = "NOT_REPAIRED";
    public static readonly IReadOnlyList<string> All = [Repaired, ReplacedByManufacturer, NotRepaired];
}

public static class ReplacementFundings
{
    public const string Warranty = "WARRANTY";
    public const string Purchased = "PURCHASED";
    public static readonly IReadOnlyList<string> All = [Warranty, Purchased];
}

/// <summary>
/// The financial record of a failed paid off-site repair. SmartSolar does not refund in the application (2026-12-12): a failed paid repair is recorded as
/// <see cref="UnresolvedPaidRepair"/> and nothing blocks the request's closure (no in-app resolution exists). The retired refund rule (Business V3) wrote
/// REFUND_PENDING, REFUNDED, NO_REFUND_DUE and REQUIRES_FINANCIAL_REVIEW: those values stay valid in the database for the stored history only.
/// </summary>
public static class FinancialResolutionStatuses
{
    /// <summary>A paid repair failed (any settlement with the customer happens outside the system).</summary>
    public const string UnresolvedPaidRepair = "UNRESOLVED_PAID_REPAIR";
    /// <summary>Every value the database accepts: the current one and the history of the retired refund rule.</summary>
    public static readonly IReadOnlyList<string> All = [UnresolvedPaidRepair, "REFUND_PENDING", "REFUNDED", "NO_REFUND_DUE", "REQUIRES_FINANCIAL_REVIEW"];
}

public static class OffSiteLabels
{
    /// <summary>The device is off site and its item is covered by a warranty.</summary>
    public const string UnderWarranty = "Đang bảo hành";
    /// <summary>The device is off site for a repair that is not a warranty case.</summary>
    public const string UnderRepair = "Đang sửa chữa";

    public static bool IsWarranty(string coverage) => coverage is ItemCoverages.InstallationWarranty or ItemCoverages.RepairWarranty or ItemCoverages.ManufacturerWarranty
        or ItemCoverages.WarrantyExtension;
}

/// <summary>Why a started replacement is not approved yet (derived, not stored).</summary>
public static class ReplacementBlockers
{
    /// <summary>Free replacement entitled (decided by the backend): waiting for the Manager to register the physical replacement device.</summary>
    public const string AwaitingReplacementDevice = "AWAITING_REPLACEMENT_DEVICE";
    /// <summary>2026-12-14: the free-replacement entitlement lacks facts or evidence: the technician supplies them (nothing granted or charged meanwhile).</summary>
    public const string EntitlementInformationRequired = "ENTITLEMENT_INFORMATION_REQUIRED";
    /// <summary>Not warranty-covered (chargeable / disaster support): who pays for a replacement is not defined; a Manager must resolve it outside this flow.</summary>
    public const string FinancialEligibilityUnresolved = "FINANCIAL_ELIGIBILITY_UNRESOLVED";
    /// <summary>Repair failed and no free replacement is due (final): a Manager authorizes the unrepaired return; a new device is sold through Flow 2. Previously: a Manager confirms the replacement facts, proposes a chargeable replacement or authorizes the unrepaired return.</summary>
    public const string ResolutionRequired = "RESOLUTION_REQUIRED";
}

public static class EquipmentPickupLimits
{
    public const int MaxItemsPerReceipt = 50;
}
