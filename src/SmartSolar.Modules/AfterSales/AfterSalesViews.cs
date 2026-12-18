using System.Text.Json;
using SmartSolar.Modules.Installations;

namespace SmartSolar.Modules.AfterSales;

public sealed record ServiceItemView(Guid ItemId, Guid? AssetId, string Description, string Diagnosis, string? RequiredParts, string Coverage, string? CoverageReason,
    string Status, bool IsSupplementary, Guid? QuotationId, string? WorkResult, string? PartsUsed,
    IReadOnlyList<string>? CoveredRemedies = null, IReadOnlyList<string>? PayableRemedies = null, string? EntitlementOutcome = null);

public sealed record ServiceVisitView(Guid VisitId, string Purpose, string Status, Guid? TechnicianUserId, string? TechnicianName, DateTimeOffset StartsAt,
    DateTimeOffset EndsAt, string? AssignmentStatus, bool CustomerConfirmationRequired, DateTimeOffset? CustomerConfirmedAt, DateTimeOffset? StartedAt,
    string? Report, DateTimeOffset? ReportedAt, string? FindingNote, string? CompanyRescheduleReason, string? AfterHoursReason = null);

public sealed record ServiceQuotationView(Guid QuotationId, int Version, bool IsSupplementary, string Status, JsonElement Lines, decimal PartsAmount, decimal LaborAmount,
    decimal TotalAmount, decimal DisasterSupportAmount, decimal CustomerAmount, int? RepairWarrantyMonths, string? Note, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt,
    DateTimeOffset? AcceptedAt, DateTimeOffset? PaidAt, Guid? CurrentPaymentAttemptId, string IssuedByRole = QuotationIssuers.Sales, decimal TransportAmount = 0);

public sealed record DisasterClaimView(Guid ClaimId, string DisasterType, DateTimeOffset IncidentOccurredAt, string Status, string? DecisionReason,
    DateTimeOffset? ReconsiderationRequestedAt, bool CanRequestReconsideration, Guid? SubscriptionId, decimal CoveragePercent, decimal PerIncidentLimit,
    decimal SupportReserved, decimal SupportConsumed, Guid? CoverageAllocationId = null);

public sealed record ServiceEvidenceView(Guid EvidenceId, Guid? VisitId, Guid FileId, string? Caption, DateTimeOffset AddedAt);

public sealed record AfterSalesEventView(string EventType, Guid? ActorUserId, string? Detail, DateTimeOffset CreatedAt);

/// <summary>Another open request of the same installation (a non-blocking duplicate warning).</summary>
public sealed record PossibleDuplicateView(Guid RequestId, string RequestNumber, string Kind, string Status, string Description, DateTimeOffset CreatedAt);

public sealed record ServiceRequestView(
    Guid RequestId, string RequestNumber, string Kind, string Status, Guid ProjectId, string Description, Guid? SuspectedAssetId, DateTimeOffset? PreferredStartsAt,
    DateTimeOffset? InstallationWarrantyEndsAt, bool WithinInstallationWarranty, bool WithinRepairWarranty, Guid? WarrantySourceRequestId, Guid? OriginRequestId,
    Guid? DuplicateOfRequestId, string? Outcome, string? CustomerDecisionReason, DateTimeOffset? AcceptanceRequestedAt,
    DateTimeOffset? CompletedAt, int? RepairWarrantyMonths, DateTimeOffset? RepairWarrantyStartsAt, DateTimeOffset? RepairWarrantyEndsAt,
    DateTimeOffset? CancellationRequestedAt, string? CancellationReason, DateTimeOffset? CancelledAt, DateTimeOffset CreatedAt, int Revision,
    IReadOnlyList<ServiceItemView> Items, IReadOnlyList<ServiceVisitView> Visits, IReadOnlyList<ServiceQuotationView> Quotations, DisasterClaimView? Claim,
    IReadOnlyList<ServiceEvidenceView> Evidence, IReadOnlyList<PossibleDuplicateView> PossibleDuplicates, IReadOnlyList<AfterSalesEventView>? History,
    IReadOnlyList<PickupReceiptView>? EquipmentPickups = null, string? Stage = null, int StageStep = 0, string? StageDetail = null,
    IReadOnlyList<SubscriptionView>? PurchasedPackages = null);

/// <summary>A Manager-approved manufacturer replacement of a picked-up device (<see cref="ApprovedByUserId"/> is null in the customer's view).</summary>
public sealed record PickupReplacementView(string Manufacturer, string Model, string SerialNumber, string? Specifications, string Reason, Guid EvidenceId,
    Guid? ApprovedByUserId, DateTimeOffset ApprovedAt);

/// <summary>
/// One device of a pickup receipt: its original identity (snapshot), condition, evidence, off-site state and return. <see cref="Label"/> is the
/// customer-facing Vietnamese label while UNDER_REPAIR (Đang bảo hành for a warranty item, Đang sửa chữa otherwise).
/// </summary>
public sealed record PickupItemView(Guid PickupItemId, Guid AssetId, Guid ServiceItemId, string Manufacturer, string Model, string OriginalSerialNumber,
    string PhysicalCondition, string ReportedFault, Guid EquipmentPhotoEvidenceId, Guid SerialLabelEvidenceId, string Status, string? Label, string Coverage,
    string? RepairOutcome, DateTimeOffset? ReceivedBackAt, string? ProgressNote, PickupReplacementView? Replacement, string? ReturnedSerialNumber,
    Guid? ReturnPhotoEvidenceId, Guid? ReturnSerialLabelEvidenceId, DateTimeOffset? ReinstalledAt, Guid? ReplacementAssetId,
    DateTimeOffset? ReplacementRequiredAt = null, Guid? OutcomeEvidenceId = null, string? OriginalDisposition = null, string? ReplacementBlocker = null,
    string? ReplacementFunding = null, string? ReplacementEligibilityResult = null, DateTimeOffset? UnrepairedReturnAuthorizedAt = null,
    string? UnrepairedReturnReason = null, DateTimeOffset? ReturnReadyAt = null, DateTimeOffset? ReturnBookedAt = null, DateTimeOffset? ReturnPreferredStartsAt = null,
    DateTimeOffset? HandedBackAt = null, DateTimeOffset? ReturnAcknowledgedAt = null, string? ReturnKind = null, bool CanBookReturn = false,
    bool ReturnReceiptConfirmationRequired = false, Guid? ReturnBookingId = null, string? ReplacementBasis = null,
    ReplacementPurchaseFact? ReplacementPurchase = null);

/// <summary>What the customer gets back from an off-site repair (derived): the repaired original, the approved replacement, or the original unrepaired.</summary>
public static class ReturnKinds
{
    public const string RepairedOriginal = "REPAIRED_ORIGINAL";
    public const string Replacement = "REPLACEMENT";
    public const string UnrepairedOriginal = "UNREPAIRED_ORIGINAL";
}

/// <summary>
/// One installed equipment row for staff lookup (Sales / Manager / Admin, read-only): identity, product, installation / contract / customer / site
/// context, warranty, status, off-site state and replacement lineage. <see cref="Quantity"/> &gt; 1 is a count-based lot without serial.
/// </summary>
public sealed record EquipmentRecordView(Guid AssetId, Guid? ProductId, string? ProductName, string AssetType, string Manufacturer, string Model, string? SerialNumber,
    int Quantity, string? PositionCode, Guid ProjectId, Guid ContractId, string ContractNumber, Guid CustomerUserId, string? CustomerName, Guid PropertySiteId,
    DateTimeOffset RegisteredAt, DateTimeOffset? HandoverAt, int? WarrantyMonths, string? WarrantySource, DateTimeOffset? WarrantyStartsAt, DateTimeOffset? WarrantyEndsAt,
    string Status, string? OffSiteStatus, Guid? ReplacesAssetId, Guid? ReplacedByAssetId, Guid? ServiceRequestId);

/// <summary>Electronic equipment pickup receipt (customer, site and technician come from its request and visit).</summary>
public sealed record PickupReceiptView(Guid ReceiptId, string ReceiptNumber, Guid RequestId, string RequestNumber, Guid VisitId, Guid CustomerUserId,
    Guid ProjectId, Guid PropertySiteId, string? SiteAddress, Guid TechnicianUserId, string? TechnicianName, string Purpose, string DestinationType,
    string DestinationName, string? ManufacturerReference, DateTimeOffset? ExpectedReturnAt, string? Notes, string Status, DateTimeOffset PickedUpAt,
    DateTimeOffset TechnicianAcknowledgedAt, DateTimeOffset? CustomerAcknowledgedAt, string? CustomerAcknowledgementNote, DateTimeOffset? CancelledAt,
    string? CancellationReason, int ItemCount, int Revision, IReadOnlyList<PickupItemView> Items);

/// <param name="Stage">Progress stage (<see cref="ServiceRequestStages"/>); null for SCHEDULED / IN_PROGRESS in list rows (inspection or repair: read the detail).</param>
public sealed record ServiceRequestSummary(Guid RequestId, string RequestNumber, string Kind, string Status, Guid ProjectId, string Description,
    DateTimeOffset? PreferredStartsAt, DateTimeOffset CreatedAt, string? Stage = null, int StageStep = 0, string? StageDetail = null);

/// <summary>An installed row: a serialised device (<see cref="SerialNumber"/> set, <see cref="Quantity"/> 1) or a lot confirmed by count (<see cref="SerialNumber"/> null).</summary>
public sealed record AssetView(Guid AssetId, string AssetType, string Manufacturer, string Model, string? SerialNumber, string? PositionCode, string Status,
    Guid? ReplacesAssetId, Guid? ServiceRequestId, string? Specifications, int? WarrantyMonths = null, string? WarrantySource = null,
    DateTimeOffset? WarrantyStartsAt = null, DateTimeOffset? WarrantyEndsAt = null, int Quantity = 1, string? OffSiteStatus = null, string? OffSiteLabel = null,
    DateTimeOffset? NonOperationalSince = null, string? NonOperationalReason = null, Guid? ReplacedByAssetId = null,
    AssetReplacementPurchaseView? ReplacementPurchase = null);

/// <summary>
/// The latest paid replacement purchase (REPLACEMENT_PURCHASE survey request) opened for a device, whatever its origin (2026-12-18): ON_SITE (damaged device
/// found during a visit, <see cref="OriginPickupItemId"/> null) or OFF_SITE (unrepaired device returned from the workshop). <see cref="IsOpen"/>: still in
/// progress; a CLOSED purchase whose contract was signed and installed replaced the device (<see cref="AssetView.ReplacedByAssetId"/>).
/// </summary>
public sealed record AssetReplacementPurchaseView(Guid SurveyRequestId, string Origin, string Status, bool IsOpen, Guid OriginServiceRequestId,
    Guid? OriginPickupItemId, Guid? OriginServiceItemId, Guid? AppointmentId, string? AppointmentStatus, Guid? QuotationId, string? QuotationStatus,
    Guid? ContractId, string? ContractNumber, string? ContractStatus, DateTimeOffset OpenedAt);

public static class ReplacementPurchaseOrigins
{
    public const string OnSite = "ON_SITE";
    public const string OffSite = "OFF_SITE";
}

/// <summary>Customer view of one installation's after-sales coverage. <see cref="WarrantyStatus"/> is one of <see cref="InstallationWarrantyStatuses"/>.</summary>
public sealed record WarrantyView(Guid ProjectId, DateTimeOffset? HandoverAt, int? WarrantyMonths, DateTimeOffset? WarrantyEndsAt, bool UnderWarranty,
    IReadOnlyList<AssetView> Assets, IReadOnlyList<SubscriptionView> Subscriptions, string WarrantyStatus);

/// <summary>
/// Installation warranty state. NOT_RECORDED: the contract was signed before warranty durations existed and states no months; the
/// system never invents a duration (a Manager decides such cases from the signed document).
/// </summary>
public static class InstallationWarrantyStatuses
{
    public const string NotHandedOver = "NOT_HANDED_OVER";
    public const string NotRecorded = "NOT_RECORDED";
    public const string Active = "ACTIVE";
    public const string Expired = "EXPIRED";
}

public sealed record SubscriptionView(Guid SubscriptionId, Guid ContractId, Guid? ProjectId, string Kind, string Status, string PackageName, decimal Price,
    int DurationMonths, IReadOnlyList<int> VisitMonths, IReadOnlyList<string> CoveredDisasterTypes, decimal? CoveragePercent, decimal? PerIncidentLimit,
    decimal? TermLimit, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, DateTimeOffset? CoverageStartsAt, decimal SupportReserved, decimal SupportConsumed,
    decimal? SupportAvailable, DateTimeOffset? CheckoutExpiresAt, Guid? CurrentPaymentAttemptId, DateTimeOffset? PaidAt,
    DateTimeOffset? CancellationRequestedAt, string CoverageScope = CoverageScopes.Installation,
    decimal? UnitPrice = null, int? CoveredUnits = null, IReadOnlyList<CoverageAllocationView>? CoveredPanels = null, Guid? ContractServicePackageId = null,
    Guid? RenewsSubscriptionId = null, string? EntitlementState = null, DateTimeOffset? WaitingPeriodEndsAt = null);

/// <summary>
/// Whether a purchased service package protects anything now (2026-12-14), derived from its status and its own term — separate from, and never merged into,
/// the original manufacturer warranty or the contract's warranty snapshot. Only ACTIVE is an entitlement in force.
/// </summary>
public static class PackageEntitlementStates
{
    /// <summary>Checkout open: not paid, protects nothing.</summary>
    public const string PendingPayment = "PENDING_PAYMENT";
    /// <summary>Paid, term not started yet (e.g. a queued renewal, or a bundled package before handover): protects nothing yet.</summary>
    public const string NotYetEffective = "NOT_YET_EFFECTIVE";
    /// <summary>Term started, inside the disaster waiting period: incidents before <c>waitingPeriodEndsAt</c> are not covered.</summary>
    public const string WaitingPeriod = "WAITING_PERIOD";
    /// <summary>In force now.</summary>
    public const string Active = "ACTIVE";
    /// <summary>Term ended.</summary>
    public const string Expired = "EXPIRED";
    /// <summary>Checkout expired or cancelled: never in force.</summary>
    public const string Inactive = "INACTIVE";

    public static string Of(ServiceSubscription s, DateTimeOffset now)
    {
        if (s.Status == SubscriptionStatuses.AwaitingPayment) return PendingPayment;
        if (s.Status is SubscriptionStatuses.CheckoutExpired or SubscriptionStatuses.Cancelled || s.PaidAt is null) return Inactive;
        if (s.Status == SubscriptionStatuses.Expired || s.EndsAt is { } end && end <= now) return Expired;
        if (s.StartsAt is not { } start || start > now) return NotYetEffective;
        if (s.CoverageStartsAt is { } coverage && coverage > now) return WaitingPeriod;
        return Active;
    }

    /// <summary>The end of the waiting period when the term has one (coverage starts after the term start), otherwise null.</summary>
    public static DateTimeOffset? WaitingPeriodEnd(ServiceSubscription s)
        => s is { StartsAt: { } start, CoverageStartsAt: { } coverage } && coverage > start ? coverage : null;
}

/// <param name="ImageUrl">Cover picture (absolute https URL), or null when the package has none.</param>
public sealed record PackageView(Guid PackageId, string Kind, string Name, string? Description, decimal Price, int DurationMonths, IReadOnlyList<int> VisitMonths,
    IReadOnlyList<string> CoveredDisasterTypes, decimal? CoveragePercent, decimal? PerIncidentLimit, decimal? TermLimit, bool IsActive, int Revision, string? ImageUrl = null,
    string PricingUnit = PackagePricingUnits.PerInstallationLegacy);

public sealed record WarrantyOptionView(Guid OptionId, string Kind, int Months, bool IsDefault, bool IsActive);

public sealed record SalesTaskView(Guid TaskId, string TaskType, string Status, Guid? RequestId, Guid CustomerUserId, Guid? AssignedSalesUserId,
    DateTimeOffset? ClaimedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, string? Outcome, string? Note, DateTimeOffset CreatedAt, int Revision);


public sealed record NotificationView(Guid NotificationId, string Type, string Message, Guid? RequestId, Guid? SubscriptionId, DateTimeOffset CreatedAt, DateTimeOffset? ReadAt);

/// <summary>Maps entities to views; every timestamp is shown in the business time zone.</summary>
public sealed class AfterSalesViews(IAfterSalesUnitOfWork data, Scheduling.Domain.WorkingCalendar calendar, TimeProvider? time = null)
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;

    private DateTimeOffset L(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, calendar.TimeZone);
    private DateTimeOffset? L(DateTimeOffset? value) => value is { } v ? L(v) : null;

    /// <summary>Full request view. <paramref name="forStaff"/> adds the audit history; customers never see internal events.</summary>
    public async Task<ServiceRequestView> RequestAsync(ServiceRequest r, bool forStaff, CancellationToken token)
    {
        var items = await data.ListItemsAsync(r.Id, false, token);
        var visits = await data.ListVisitsAsync(r.Id, false, token);
        var quotations = await data.ListQuotationsAsync(r.Id, false, token);
        var claim = await data.FindClaimForRequestAsync(r.Id, false, token);
        var evidence = await data.ListEvidenceAsync(r.Id, token);
        var names = await data.GetUserNamesAsync(visits.Where(v => v.TechnicianUserId is not null).Select(v => v.TechnicianUserId!.Value).ToList(), token);
        var events = await data.ListEventsAsync(EventSubjects.Request, r.Id, token);
        // Manager-authorized after-hours visits (2026-12-08): the reason is in the history event "{visitId} {reason}".
        var afterHours = events.Where(e => e.EventType == AfterHoursRules.EventType && e.Detail is { Length: > 37 } && Guid.TryParse(e.Detail[..36], out _))
            .GroupBy(e => Guid.Parse(e.Detail![..36])).ToDictionary(g => g.Key, g => g.Last().Detail![37..]);
        var visitViews = new List<ServiceVisitView>();
        foreach (var v in visits)
        {
            var assignment = await data.FindCurrentAssignmentAsync(v.Id, false, token);
            visitViews.Add(new ServiceVisitView(v.Id, v.Purpose, v.Status, v.TechnicianUserId, v.TechnicianUserId is { } t ? names.GetValueOrDefault(t) : null,
                L(v.StartsAt), L(v.EndsAt), assignment?.Status, v.CustomerConfirmationRequired, L(v.CustomerConfirmedAt), L(v.StartedAt), v.Report, L(v.ReportedAt),
                v.FindingNote, v.CompanyRescheduleReason, afterHours.GetValueOrDefault(v.Id)));
        }
        var duplicates = ServiceRequestStatuses.IsFinal(r.Status)
            ? []
            : (await data.ListRequestsAsync(new RequestFilter(ProjectId: r.ProjectId), token))
                .Where(o => o.Id != r.Id && !ServiceRequestStatuses.IsFinal(o.Status) && o.Kind == ServiceRequestKinds.Fault && r.Kind == ServiceRequestKinds.Fault)
                .Select(o => new PossibleDuplicateView(o.Id, o.RequestNumber, o.Kind, o.Status, o.Description, L(o.CreatedAt))).ToList();
        var history = forStaff
            ? events.Select(e => new AfterSalesEventView(e.EventType, e.ActorUserId, e.Detail, L(e.CreatedAt))).ToList()
            : null;
        return new ServiceRequestView(r.Id, r.RequestNumber, r.Kind, r.Status, r.ProjectId, r.Description, r.SuspectedAssetId, L(r.PreferredStartsAt),
            L(r.InstallationWarrantyEndsAt), r.WithinInstallationWarranty, r.WithinRepairWarranty, r.WarrantySourceRequestId, r.OriginRequestId, r.DuplicateOfRequestId,
            r.Outcome, r.CustomerDecisionReason, L(r.AcceptanceRequestedAt), L(r.CompletedAt), r.RepairWarrantyMonths,
            L(r.RepairWarrantyStartsAt), L(r.RepairWarrantyEndsAt), L(r.CancellationRequestedAt), r.CancellationReason, L(r.CancelledAt), L(r.CreatedAt), r.Revision,
            items.Select(Item).ToList(), visitViews, quotations.Select(Quotation).ToList(), claim is null ? null : Claim(claim),
            evidence.Select(e => new ServiceEvidenceView(e.Id, e.VisitId, e.FileId, e.Caption, L(e.AddedAt))).ToList(), duplicates, history,
            // Equipment is only picked up during a repair or rework visit: other requests have no receipt to read.
            visits.Any(v => v.Purpose is VisitPurposes.Repair or VisitPurposes.Rework) ? await PickupReceiptsAsync(r, forStaff, token) : []) with
        {
            // Progress (Kiểm tra → Sửa chữa → Nghiệm thu): the inspection is over once items were diagnosed or a non-inspection visit exists.
            Stage = ServiceRequestStages.Of(r.Status, items.Count > 0 || visits.Any(v => v.Purpose != VisitPurposes.Inspection)),
            StageStep = ServiceRequestStages.StepOf(ServiceRequestStages.Of(r.Status, items.Count > 0 || visits.Any(v => v.Purpose != VisitPurposes.Inspection))),
            StageDetail = ServiceRequestStages.DetailOf(r.Status),
            // Purchased packages of the installation, next to (never merged into) the original warranty.
            PurchasedPackages = await PurchasedPackagesAsync(r.ProjectId, token),
        };
    }

    /// <summary>The request's pickup receipts, oldest first, with their devices (empty when nothing was picked up).</summary>
    public async Task<IReadOnlyList<PickupReceiptView>> PickupReceiptsAsync(ServiceRequest r, bool forStaff, CancellationToken token)
    {
        var receipts = await data.ListPickupReceiptsAsync(r.Id, false, token);
        if (receipts.Count == 0) return [];
        var items = (await data.ListPickupItemsAsync(receipts.Select(x => x.Id).ToList(), false, token)).ToLookup(i => i.ReceiptId);
        var serviceItems = (await data.ListItemsAsync(r.Id, false, token)).ToDictionary(i => i.Id);
        var coverage = serviceItems.ToDictionary(p => p.Key, p => p.Value.Coverage);
        var visits = (await data.ListVisitsAsync(r.Id, false, token)).ToDictionary(v => v.Id);
        // A scheduled / started visit returns the ready devices: no separate booking meanwhile.
        var openVisit = visits.Values.Any(v => v.Status is VisitStatuses.Scheduled or VisitStatuses.InProgress);
        // Paid replacement purchases (new contracts) opened from these devices: the latest one per device (traceability to the new Flow 2 lifecycle).
        var purchases = (await data.ListReplacementPurchasesAsync(items.SelectMany(g => g).Select(i => i.Id).ToList(), token))
            .Where(p => p.PickupItemId is not null).GroupBy(p => p.PickupItemId!.Value).ToDictionary(g => g.Key, g => g.First());
        var technicians = receipts.Select(x => visits.TryGetValue(x.VisitId, out var v) ? v.TechnicianUserId : null).OfType<Guid>().Distinct().ToList();
        var names = await data.GetUserNamesAsync(technicians, token);
        var address = await data.GetSiteAddressAsync(r.PropertySiteId, token);
        return receipts.Select(x =>
        {
            var technician = visits.TryGetValue(x.VisitId, out var visit) && visit.TechnicianUserId is { } t ? t : Guid.Empty;
            var devices = items[x.Id].Select(i => PickupItem(i, coverage.GetValueOrDefault(i.ServiceItemId) ?? ItemCoverages.Pending, x.Status, forStaff,
                serviceItems.TryGetValue(i.ServiceItemId, out var serviceItem) ? serviceItem : null, openVisit)
                with { ReplacementPurchase = purchases.GetValueOrDefault(i.Id) }).ToList();
            return new PickupReceiptView(x.Id, x.ReceiptNumber, r.Id, r.RequestNumber, x.VisitId, r.CustomerUserId, r.ProjectId, r.PropertySiteId,
                address, technician, names.GetValueOrDefault(technician), x.Purpose, x.DestinationType, x.DestinationName, x.ManufacturerReference, L(x.ExpectedReturnAt),
                x.Notes, x.Status, L(x.PickedUpAt), L(x.TechnicianAcknowledgedAt), L(x.CustomerAcknowledgedAt), x.CustomerAcknowledgementNote, L(x.CancelledAt),
                x.CancellationReason, devices.Count, x.Revision, devices);
        }).ToList();
    }

    private PickupItemView PickupItem(EquipmentPickupItem i, string coverage, string receiptStatus, bool forStaff, ServiceItem? serviceItem = null,
        bool openVisit = false)
        => PickupItem(i, coverage, receiptStatus, forStaff, serviceItem?.ReplacementEligibilityResult, openVisit,
            serviceItem is null ? null : WarrantyDiagnosisService.StoredReplacement(serviceItem)?.Basis);

    private PickupItemView PickupItem(EquipmentPickupItem i, string coverage, string receiptStatus, bool forStaff, string? replacementEligibility, bool openVisit,
        string? replacementBasis)
        => new(i.Id, i.AssetId, i.ServiceItemId, i.OriginalManufacturer, i.OriginalModel, i.OriginalSerialNumber, i.PhysicalCondition, i.ReportedFault,
            i.EquipmentPhotoEvidenceId, i.SerialLabelEvidenceId, i.Status, OffSiteLabel(i.Status, receiptStatus, coverage), coverage, i.RepairOutcome, L(i.ReceivedBackAt),
            i.ProgressNote,
            i.ReplacementSerialNumber is null ? null : new PickupReplacementView(i.ReplacementManufacturer!, i.ReplacementModel!, i.ReplacementSerialNumber,
                i.ReplacementSpecifications, i.ReplacementReason!, i.ReplacementEvidenceId!.Value, forStaff ? i.ReplacementApprovedByUserId : null, L(i.ReplacementApprovedAt!.Value)),
            i.ReturnedSerialNumber, i.ReturnPhotoEvidenceId, i.ReturnSerialLabelEvidenceId, L(i.ReinstalledAt), i.ReplacementAssetId,
            L(i.ReplacementRequiredAt), i.OutcomeEvidenceId, i.OriginalDisposition,
            Blocker(i, replacementEligibility, coverage), i.ReplacementFunding, replacementEligibility, L(i.UnrepairedReturnAuthorizedAt), i.UnrepairedReturnReason,
            L(i.ReturnReadyAt), L(i.ReturnBookedAt), L(i.ReturnPreferredStartsAt), L(i.HandedBackAt), L(i.ReturnAcknowledgedAt), ReturnKind(i),
            i.Status == PickupItemStatuses.UnderRepair && receiptStatus == PickupReceiptStatuses.Confirmed && i.ReturnReadyAt is not null && i.ReturnBookedAt is null
                && !openVisit,
            i.Status == PickupItemStatuses.Returned && i.UnrepairedReturnAuthorizedAt is not null && i.ReturnAcknowledgedAt is null, i.ReturnBookingId, replacementBasis);

    /// <summary>
    /// Why a failed repair is not resolved yet (2026-12-14): a free replacement the backend granted waits for the physical device; missing entitlement facts
    /// wait for the technician; otherwise the unrepaired return is due (a new device is sold through Flow 2).
    /// </summary>
    private static string? Blocker(EquipmentPickupItem i, string? replacementEligibility, string coverage)
        => i.Status != PickupItemStatuses.UnderRepair || i.RepairOutcome != OffSiteRepairOutcomes.NotRepaired || i.ReplacementSerialNumber is not null
           || i.UnrepairedReturnAuthorizedAt is not null ? null
            : i.ReplacementFunding == ReplacementFundings.Warranty || replacementEligibility == Warranty.EligibilityResults.Eligible
                ? ReplacementBlockers.AwaitingReplacementDevice
            : replacementEligibility == Warranty.EligibilityResults.RequiresReview ? ReplacementBlockers.EntitlementInformationRequired
            : i.ReplacementServiceItemId is not null ? ReplacementBlockers.FinancialEligibilityUnresolved
            // A failure recorded before 2026-12-12 (replacement handling already started, not re-evaluated yet): the previous blocker.
            : replacementEligibility is null && i.ReplacementRequiredAt is not null
                ? OffSiteLabels.IsWarranty(coverage) ? ReplacementBlockers.AwaitingReplacementDevice : ReplacementBlockers.FinancialEligibilityUnresolved
            : ReplacementBlockers.ResolutionRequired;

    private static string? ReturnKind(EquipmentPickupItem i) => i.RepairOutcome switch
    {
        OffSiteRepairOutcomes.Repaired => ReturnKinds.RepairedOriginal,
        OffSiteRepairOutcomes.ReplacedByManufacturer => ReturnKinds.Replacement,
        OffSiteRepairOutcomes.NotRepaired when i.UnrepairedReturnAuthorizedAt is not null => ReturnKinds.UnrepairedOriginal,
        _ => null,
    };

    /// <summary>Customer label of a device that is off site: only once the customer acknowledged the pickup (before that it is still on site).</summary>
    public static string? OffSiteLabel(string itemStatus, string receiptStatus, string coverage)
        => itemStatus == PickupItemStatuses.UnderRepair && receiptStatus == PickupReceiptStatuses.Confirmed
            ? OffSiteLabels.IsWarranty(coverage) ? OffSiteLabels.UnderWarranty : OffSiteLabels.UnderRepair
            : null;

    /// <summary>
    /// The assets with their off-site state (UNDER_REPAIR and its label) when a confirmed pickup holds them, the device that replaced them and their latest
    /// replacement purchase (on-site or off-site origin, 2026-12-18).
    /// </summary>
    public async Task<IReadOnlyList<AssetView>> AssetsWithOffSiteAsync(IReadOnlyList<InstalledAsset> assets, CancellationToken token)
    {
        if (assets.Count == 0) return [];
        var ids = assets.Select(a => a.Id).ToList();
        var replacedBy = await data.GetReplacedByAsync(ids, token);
        var purchases = (await data.ListReplacementPurchasesForAssetsAsync(ids, token)).Where(p => p.AssetId is not null)
            .GroupBy(p => p.AssetId!.Value).ToDictionary(g => g.Key, g => PurchaseView(g.OrderByDescending(p => p.OpenedAt).First()));
        AssetView Row(InstalledAsset a) => Asset(a) with
        {
            ReplacedByAssetId = replacedBy.TryGetValue(a.Id, out var by) ? by : null,
            ReplacementPurchase = purchases.GetValueOrDefault(a.Id),
        };
        var active = await data.ListActivePickupItemsForAssetsAsync(ids, token);
        if (active.Count == 0) return assets.Select(Row).ToList();
        var labels = new Dictionary<Guid, string>();
        foreach (var item in active)
        {
            var receipt = await data.FindPickupReceiptAsync(item.ReceiptId, false, token);
            if (receipt?.Status != PickupReceiptStatuses.Confirmed) continue;
            var coverage = (await data.ListItemsAsync(receipt.RequestId, false, token)).FirstOrDefault(s => s.Id == item.ServiceItemId)?.Coverage ?? ItemCoverages.Pending;
            labels[item.AssetId] = OffSiteLabel(item.Status, receipt.Status, coverage)!;
        }
        return assets.Select(a => labels.TryGetValue(a.Id, out var label)
            ? Row(a) with { OffSiteStatus = PickupItemStatuses.UnderRepair, OffSiteLabel = label }
            : Row(a)).ToList();
    }

    private AssetReplacementPurchaseView PurchaseView(ReplacementPurchaseFact p)
        => new(p.SurveyRequestId, p.PickupItemId is null ? ReplacementPurchaseOrigins.OnSite : ReplacementPurchaseOrigins.OffSite, p.SurveyRequestStatus, p.IsOpen,
            p.ServiceRequestId, p.PickupItemId, p.ServiceItemId, p.AppointmentId, p.AppointmentStatus, p.QuotationId, p.QuotationStatus, p.ContractId,
            p.ContractNumber, p.ContractStatus, L(p.OpenedAt));

    /// <summary>One list row; <paramref name="inspected"/> = the inspection is over (same rule as the detail view), so the stage is always set.</summary>
    public ServiceRequestSummary Summary(ServiceRequest r, bool inspected)
        => new(r.Id, r.RequestNumber, r.Kind, r.Status, r.ProjectId, r.Description, L(r.PreferredStartsAt), L(r.CreatedAt), ServiceRequestStages.Of(r.Status, inspected),
            ServiceRequestStages.StepOf(ServiceRequestStages.Of(r.Status, inspected)), ServiceRequestStages.DetailOf(r.Status));

    /// <summary>List rows with the same stage as the detail view, from one batched lookup for the whole list (no per-row query).</summary>
    public async Task<IReadOnlyList<ServiceRequestSummary>> SummariesAsync(IReadOnlyList<ServiceRequest> requests, CancellationToken token)
    {
        var inspected = await data.ListInspectedRequestIdsAsync(requests.Select(r => r.Id).ToList(), token);
        return requests.Select(r => Summary(r, inspected.Contains(r.Id))).ToList();
    }

    public static ServiceItemView Item(ServiceItem i)
        => new(i.Id, i.AssetId, i.Description, i.Diagnosis, i.RequiredParts, i.Coverage, i.CoverageReason, i.Status, i.IsSupplementary, i.QuotationId, i.WorkResult, i.PartsUsed,
            // Partial warranty: what the warranty covers is shown apart from what the customer pays.
            string.IsNullOrEmpty(i.ChargeableRemedies) ? null : WarrantyDiagnosisService.RequiredRemedies(i.RepairMethod, i).Except(ItemCoverages.ChargeableOf(i)).ToList(),
            string.IsNullOrEmpty(i.ChargeableRemedies) ? null : ItemCoverages.ChargeableOf(i), WarrantyDiagnosisService.EntitlementOf(i).Outcome);

    public ServiceQuotationView Quotation(ServiceQuotation q)
        => new(q.Id, q.Version, q.IsSupplementary, q.Status, JsonDocument.Parse(q.LinesJson).RootElement.Clone(), q.PartsAmount, q.LaborAmount, q.TotalAmount,
            q.DisasterSupportAmount, q.CustomerAmount, q.RepairWarrantyMonths, q.Note, L(q.IssuedAt), L(q.ExpiresAt), L(q.AcceptedAt), L(q.PaidAt), q.CurrentPaymentAttemptId, q.IssuedByRole, q.TransportAmount);

    public DisasterClaimView Claim(DisasterClaim c)
        => new(c.Id, c.DisasterType, L(c.IncidentOccurredAt), c.Status, c.DecisionReason, L(c.ReconsiderationRequestedAt),
            c.Status == ClaimStatuses.Rejected && c.ReconsiderationRequestedAt is null, c.SubscriptionId, c.CoveragePercent, c.PerIncidentLimit, c.SupportReserved,
            c.SupportConsumed, c.CoverageAllocationId);

    public static AssetView Asset(InstalledAsset a)
        => new(a.Id, a.AssetType, a.Manufacturer, a.Model, a.SerialNumber, a.PositionCode, a.Status, a.ReplacesAssetId, a.ServiceRequestId, a.Specifications,
            a.WarrantyMonths, a.WarrantySource, a.WarrantyStartsAt, a.WarrantyEndsAt, a.Quantity, NonOperationalSince: a.NonOperationalSince,
            NonOperationalReason: a.NonOperationalReason);

    /// <summary>
    /// Purchased packages of an installation contract with their covered devices, for the warranty views (2026-12-14): allocations and assets are loaded once
    /// for all subscriptions (no per-subscription query). Separate from the contract's frozen warranty schedule.
    /// </summary>
    public async Task<IReadOnlyList<SubscriptionView>> SubscriptionsAsync(IReadOnlyList<ServiceSubscription> subscriptions, CancellationToken token)
    {
        var panelScoped = subscriptions.Where(s => s.CoverageScope == CoverageScopes.Panel).Select(s => s.Id).ToList();
        var allocations = panelScoped.Count == 0 ? [] : await data.ListCoverageAllocationsAsync(panelScoped, token);
        var assetIds = allocations.Select(a => a.InstalledAssetId).Distinct().ToList();
        var assets = assetIds.Count == 0 ? new Dictionary<Guid, Installations.InstalledAsset>() : (await data.ListAssetsByIdAsync(assetIds, token)).ToDictionary(a => a.Id);
        var bySubscription = allocations.ToLookup(a => a.SubscriptionId);
        return subscriptions.Select(s => Subscription(s, s.CoverageScope == CoverageScopes.Panel
            ? bySubscription[s.Id].Select(a => assets.TryGetValue(a.InstalledAssetId, out var asset)
                ? new CoverageAllocationView(a.Id, a.InstalledAssetId, a.UnitCount, asset.Manufacturer, asset.Model, asset.SerialNumber, asset.SerialNumber is null, asset.Status)
                : new CoverageAllocationView(a.Id, a.InstalledAssetId, a.UnitCount, "", "", null, false, "UNKNOWN")).ToList()
            : null)).ToList();
    }

    /// <summary>The purchased packages of the installation a request belongs to (every state; <c>entitlementState</c> says which protect now).</summary>
    public async Task<IReadOnlyList<SubscriptionView>> PurchasedPackagesAsync(Guid projectId, CancellationToken token)
        => await data.GetInstallationAsync(projectId, token) is { } installation
            ? await SubscriptionsAsync(await data.ListSubscriptionsForContractAsync(installation.ContractId, false, token), token)
            : [];

    public async Task<SubscriptionView> SubscriptionAsync(ServiceSubscription s, CancellationToken token)
        => Subscription(s, s.CoverageScope == CoverageScopes.Panel ? await CoveredPanelsAsync(s, token) : null);

    private SubscriptionView Subscription(ServiceSubscription s, IReadOnlyList<CoverageAllocationView>? coveredPanels)
    {
        return new SubscriptionView(s.Id, s.ContractId, s.ProjectId, s.Kind, s.Status, s.PackageName, s.Price, s.DurationMonths, AfterSalesRules.ParseMonths(s.VisitMonths),
            AfterSalesRules.ParseList(s.CoveredDisasterTypes), s.CoveragePercent, s.PerIncidentLimit, s.TermLimit, L(s.StartsAt), L(s.EndsAt), L(s.CoverageStartsAt),
            s.SupportReserved, s.SupportConsumed, s.TermLimit is null ? null : s.SupportAvailable, L(s.CheckoutExpiresAt), s.CurrentPaymentAttemptId, L(s.PaidAt),
            L(s.CancellationRequestedAt), s.CoverageScope, s.UnitPrice, s.CoveredUnits, coveredPanels,
            s.ContractServicePackageId, s.RenewsSubscriptionId, PackageEntitlementStates.Of(s, clock.GetUtcNow()), L(PackageEntitlementStates.WaitingPeriodEnd(s)));
    }

    /// <summary>The real panel rows a PANEL-scope term protects (a replaced panel keeps its row as history, with its status).</summary>
    private async Task<IReadOnlyList<CoverageAllocationView>> CoveredPanelsAsync(ServiceSubscription s, CancellationToken token)
    {
        var allocations = await data.ListCoverageAllocationsAsync([s.Id], token);
        var assets = s.ProjectId is { } projectId ? (await data.ListAssetsAsync(projectId, false, token)).ToDictionary(a => a.Id) : [];
        return allocations.Select(a => assets.TryGetValue(a.InstalledAssetId, out var asset)
            ? new CoverageAllocationView(a.Id, a.InstalledAssetId, a.UnitCount, asset.Manufacturer, asset.Model, asset.SerialNumber, asset.SerialNumber is null, asset.Status)
            : new CoverageAllocationView(a.Id, a.InstalledAssetId, a.UnitCount, "", "", null, false, "UNKNOWN")).ToList();
    }

    public static PackageView Package(ServicePackage p)
        => new(p.Id, p.Kind, p.Name, DisasterProtectionTerms.WithDisclosure(p.Kind, p.Description), p.Price, p.DurationMonths, AfterSalesRules.ParseMonths(p.VisitMonths), AfterSalesRules.ParseList(p.CoveredDisasterTypes),
            p.CoveragePercent, p.PerIncidentLimit, p.TermLimit, p.IsActive, p.Revision, p.ImageUrl, p.PricingUnit);

    public static WarrantyOptionView Option(WarrantyOption o) => new(o.Id, o.Kind, o.Months, o.IsDefault, o.IsActive);

    public SalesTaskView Task(SalesTask t)
        => new(t.Id, t.TaskType, t.Status, t.RequestId, t.CustomerUserId, t.AssignedSalesUserId, L(t.ClaimedAt), L(t.StartedAt), L(t.CompletedAt),
            t.Outcome, t.Note, L(t.CreatedAt), t.Revision);

    public NotificationView Notification(AfterSalesNotification n) => new(n.Id, n.Type, n.Message, n.RequestId, n.SubscriptionId, L(n.CreatedAt), L(n.ReadAt));
}
