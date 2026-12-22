using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Payments;

namespace SmartSolar.Modules.AfterSales;

/// <summary>
/// The facts of an installation that after-sales rules need: owner, site, handover and the warranty months copied into the
/// issued contract (null for contracts created before Flow 3).
/// </summary>
public sealed record InstallationFacts(
    Guid ProjectId, Guid ContractId, Guid CustomerUserId, Guid PropertySiteId, string ProjectStatus, DateTimeOffset? HandoverAt,
    Guid? OperationalZoneId, int? WarrantyMonths);

/// <summary>A customer contract as seen by package purchases (the project may not exist yet).</summary>
/// <param name="PaymentPlan">Non-null for a 30/70 contract (paid per installment; never bundled with a package checkout).</param>
public sealed record ContractFacts(Guid ContractId, Guid CustomerUserId, string Status, Guid? ProjectId, string? ProjectStatus, DateTimeOffset? HandoverAt,
    string? PaymentPlan = null, DateTimeOffset? PaidAt = null, string? ContractNumber = null);

public sealed record RequestFilter(Guid? CustomerUserId = null, Guid? ProjectId = null, string? Status = null, string? Kind = null);

/// <summary>Persistence of Flow 3 (implemented in Infrastructure). Writes happen inside <see cref="ITransactionalUnitOfWork.ExecuteInTransactionAsync{T}"/>.</summary>
/// <summary>Staff equipment lookup filter: at least one criterion (never an unrestricted export). <see cref="Serial"/> matches part of a serial, case-insensitive.</summary>
public sealed record EquipmentFilter(string? Serial, Guid? CustomerUserId, Guid? ContractId, Guid? ProjectId, Guid? PropertySiteId, Guid? RequestId, string? AssetType)
{
    public bool IsEmpty => Serial is null && CustomerUserId is null && ContractId is null && ProjectId is null && PropertySiteId is null && RequestId is null;
}

public sealed record EquipmentRow(InstalledAsset Asset, Guid ContractId, string ContractNumber, Guid CustomerUserId, string? CustomerName, Guid PropertySiteId,
    DateTimeOffset? HandoverAt, string? ProductName);

/// <summary>Staff (Manager/Admin) subscription filter; every criterion is optional and they combine with AND. <see cref="Kind"/> and <see cref="Status"/> are already normalized.</summary>
public sealed record SubscriptionFilter(Guid? CustomerUserId, Guid? ContractId, Guid? ProjectId, Guid? AssetId, string? Kind, string? Status);

/// <summary>
/// One subscription with its staff read context. <see cref="PaymentItem"/>/<see cref="PaymentAttempt"/>: the checkout line that pays this subscription
/// (the settled one, else the current attempt's, else the newest); null for a bundled term (paid through its installation contract) or when none exists.
/// </summary>
public sealed record StaffSubscriptionRow(ServiceSubscription Subscription, string? ContractNumber, string? ContractStatus, string? CustomerName, string? CustomerEmail,
    PaymentAttemptItem? PaymentItem, PaymentAttempt? PaymentAttempt);

/// <summary>
/// One paid replacement purchase (a new installation contract lifecycle) of an original device: started from an irreparable off-site device
/// (<see cref="PickupItemId"/> set) or on site during a visit (2026-12-18, no pickup). <see cref="AssetId"/> is the original device.
/// <see cref="SurveyReportId"/> / <see cref="SurveyReportStatus"/>: the purchase's own survey report (since 2026-12-21 written COMPLETED at opening from
/// the original installation's survey, without an appointment); <see cref="AppointmentId"/> exists only for a purchase opened before that change.
/// </summary>
public sealed record ReplacementPurchaseFact(Guid SurveyRequestId, Guid? PickupItemId, Guid ServiceRequestId, string SurveyRequestStatus, Guid? AppointmentId,
    Guid? AppointmentTechnicianUserId, string? AppointmentStatus, Guid? QuotationId, string? QuotationStatus, Guid? ContractId, string? ContractNumber,
    string? ContractStatus, DateTimeOffset OpenedAt, Guid? AssetId = null, Guid? ServiceItemId = null, Guid? SurveyReportId = null, string? SurveyReportStatus = null)
{
    /// <summary>Still in progress (not withdrawn / closed): at most one per device.</summary>
    public bool IsOpen => SurveyRequestStatus is not ("Cancelled" or "Closed");

    /// <summary>
    /// A purchase opened before 2026-12-21 that still waits for its survey on the appointment created then: the technician of that appointment completes it
    /// from the original survey (POST …/appointments/{appointmentId}/onsite-survey/replacement-compatibility), which cancels the appointment.
    /// </summary>
    public bool AwaitsSurvey => IsOpen && SurveyReportStatus != OnSiteSurveys.OnSiteSurveyStatuses.Completed;
}

/// <summary>The completed on-site survey of the installation a device belongs to (the survey a replacement purchase reuses), with its obstacles.</summary>
public sealed record OriginalSurveyFact(Guid? SurveyRequestId, OnSiteSurveys.OnSiteSurveyReport? Report, IReadOnlyList<OnSiteSurveys.OnSiteSurveyObstacle> Obstacles);

public interface IAfterSalesUnitOfWork : ITransactionalUnitOfWork
{
    // ---- staff subscription visibility (read-only)
    /// <summary>One page of subscriptions (newest first) matching the filter, with contract, customer and payment context loaded once per page.</summary>
    Task<(IReadOnlyList<StaffSubscriptionRow> Rows, int Total)> PageStaffSubscriptionsAsync(SubscriptionFilter filter, int skip, int take, CancellationToken cancellationToken);
    /// <summary>Whole solar panels the contract was signed for (its quotation's panel quantity, else Σ SOLAR_PANEL lines); null when unknown or fractional.</summary>
    Task<int?> GetContractedPanelUnitsAsync(Guid contractId, CancellationToken cancellationToken);
    /// <summary>True when the technician is the installation's responsible technician or holds a service visit on one of its requests.</summary>
    Task<bool> IsTechnicianOfProjectAsync(Guid technicianUserId, Guid projectId, CancellationToken cancellationToken);
    Task<StaffSubscriptionRow?> GetStaffSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken);
    /// <summary>Assets by id (any installation), untracked.</summary>
    Task<IReadOnlyList<InstalledAsset>> ListAssetsByIdAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken cancellationToken);

    // ---- installations and assets
    Task<InstallationFacts?> GetInstallationAsync(Guid projectId, CancellationToken cancellationToken);
    Task<IReadOnlyList<InstallationFacts>> ListInstallationsForCustomerAsync(Guid customerUserId, CancellationToken cancellationToken);
    Task<ContractFacts?> GetContractAsync(Guid contractId, CancellationToken cancellationToken);
    /// <summary>Street, ward, district and province of a site, for the technician's visit.</summary>
    Task<string?> GetSiteAddressAsync(Guid propertySiteId, CancellationToken cancellationToken);

    Task<IReadOnlyList<InstalledAsset>> ListAssetsAsync(Guid projectId, bool track, CancellationToken cancellationToken);
    Task<InstalledAsset?> FindAssetAsync(Guid assetId, bool track, CancellationToken cancellationToken);
    Task<bool> SerialExistsAsync(string manufacturer, string serialNumber, Guid? exceptAssetId, CancellationToken cancellationToken);

    // ---- requests, items, visits, evidence
    Task<ServiceRequest?> FindRequestAsync(Guid requestId, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<ServiceRequest>> ListRequestsAsync(RequestFilter filter, CancellationToken cancellationToken);

    /// <summary>One page of requests (newest first, id as tie-breaker), filtered in SQL, with the total count of the filter.</summary>
    Task<(IReadOnlyList<ServiceRequest> Rows, int Total)> PageRequestsAsync(RequestFilter filter, int skip, int take, CancellationToken cancellationToken);
    Task<IReadOnlyList<ServiceItem>> ListItemsAsync(Guid requestId, bool track, CancellationToken cancellationToken);
    /// <summary>Items of the installation's requests that carry an item-level repair warranty (Business V3), for later warranty evaluations.</summary>
    Task<IReadOnlyList<ServiceItem>> ListRepairWarrantyItemsAsync(Guid projectId, CancellationToken cancellationToken);
    /// <summary>The item's policy-fact confirmations (CURRENT and SUPERSEDED), oldest first.</summary>
    Task<IReadOnlyList<ServiceItemFactConfirmation>> ListFactConfirmationsAsync(Guid itemId, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<ServiceVisit>> ListVisitsAsync(Guid requestId, bool track, CancellationToken cancellationToken);
    /// <summary>Of <paramref name="requestIds"/>, those whose inspection is over: an item was diagnosed or a non-inspection visit exists (two queries for a page).</summary>
    Task<IReadOnlySet<Guid>> ListInspectedRequestIdsAsync(IReadOnlyCollection<Guid> requestIds, CancellationToken cancellationToken);
    Task<ServiceVisit?> FindVisitAsync(Guid visitId, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<ServiceVisit>> ListVisitsForTechnicianAsync(Guid technicianUserId, CancellationToken cancellationToken);
    /// <summary>Inspection visits where the technician reported the diagnosis and stayed on site, whose reserved interval ended before <paramref name="now"/>.</summary>
    Task<IReadOnlyList<ServiceVisit>> ListOnSiteWaitsEndedAsync(DateTimeOffset now, CancellationToken cancellationToken);
    Task<InstallationAssignment?> FindCurrentAssignmentAsync(Guid visitId, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<ServiceEvidence>> ListEvidenceAsync(Guid requestId, CancellationToken cancellationToken);
    Task<bool> IsEvidenceFileUsedAsync(Guid fileId, CancellationToken cancellationToken);

    // ---- off-site warranty and repair (2026-12-08)
    Task<IReadOnlyList<EquipmentPickupReceipt>> ListPickupReceiptsAsync(Guid requestId, bool track, CancellationToken cancellationToken);
    Task<EquipmentPickupReceipt?> FindPickupReceiptAsync(Guid receiptId, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<EquipmentPickupItem>> ListPickupItemsAsync(IReadOnlyCollection<Guid> receiptIds, bool track, CancellationToken cancellationToken);
    Task<EquipmentPickupItem?> FindPickupItemAsync(Guid itemId, bool track, CancellationToken cancellationToken);

    /// <summary>UNDER_REPAIR pickup items of the given assets (at most one per asset).</summary>
    Task<IReadOnlyList<EquipmentPickupItem>> ListActivePickupItemsForAssetsAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<EquipmentPickupReceipt>> ListPickupReceiptsByIdsAsync(IReadOnlyCollection<Guid> receiptIds, CancellationToken cancellationToken);
    /// <summary>The customer's package disclosure acknowledgements of a contract (newest first).</summary>
    Task<IReadOnlyList<PackageDisclosureAcknowledgement>> ListDisclosureAcknowledgementsAsync(Guid contractId, bool track, CancellationToken cancellationToken);

    /// <summary>True when a device of the request is off site (UNDER_REPAIR) or picked up without the customer's acknowledgment yet.</summary>
    Task<bool> HasEquipmentOffSiteAsync(Guid requestId, CancellationToken cancellationToken);

    /// <summary>
    /// Paid replacement purchases (REPLACEMENT_PURCHASE survey requests) started for these pickup items, newest first per item, with their active survey
    /// appointment and the latest quotation / contract of the new Flow 2 lifecycle (traceability; null where not reached yet).
    /// </summary>
    Task<IReadOnlyList<ReplacementPurchaseFact>> ListReplacementPurchasesAsync(IReadOnlyCollection<Guid> pickupItemIds, CancellationToken cancellationToken);
    /// <summary>Replacement purchases (any origin, newest first) of these original devices.</summary>
    Task<IReadOnlyList<ReplacementPurchaseFact>> ListReplacementPurchasesForAssetsAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken cancellationToken);
    /// <summary>Replacement purchases (any origin, newest first) opened for these diagnosed after-sales items.</summary>
    Task<IReadOnlyList<ReplacementPurchaseFact>> ListReplacementPurchasesForItemsAsync(IReadOnlyCollection<Guid> serviceItemIds, CancellationToken cancellationToken);

    /// <summary>
    /// The survey of the installation project <paramref name="assetId"/> belongs to (device → project → survey request → its report; null report when
    /// none exists) and that report's obstacles: what a replacement purchase of the device reuses.
    /// </summary>
    Task<OriginalSurveyFact> GetOriginalSurveyAsync(Guid assetId, CancellationToken cancellationToken);

    // ---- equipment identity and lookup (2026-12-08)
    /// <summary>Takes one unit off a count-based lot atomically (only while it still holds <paramref name="expectedQuantity"/> &gt; 1 units); rows changed (0 = raced).</summary>
    Task<int> TakeUnitFromLotAsync(Guid lotAssetId, int expectedQuantity, CancellationToken cancellationToken);

    /// <summary>Gives the serial to a single-unit lot atomically (only while it has none); rows changed (0 = raced).</summary>
    Task<int> IdentifySingleUnitLotAsync(Guid lotAssetId, string serialNumber, CancellationToken cancellationToken);

    Task<IReadOnlyList<ServiceCoverageAllocation>> ListCoverageAllocationsForAssetAsync(Guid assetId, bool track, CancellationToken cancellationToken);

    /// <summary>Assets of any installation carrying this serial (case-insensitive), optionally of one manufacturer.</summary>
    Task<IReadOnlyList<InstalledAsset>> FindAssetsBySerialAsync(string serialNumber, string? manufacturer, CancellationToken cancellationToken);

    /// <summary>One page of installed equipment matching the filter (staff lookup), with its installation, contract, customer and product context.</summary>
    Task<(IReadOnlyList<EquipmentRow> Rows, int Total)> PageEquipmentAsync(EquipmentFilter filter, int skip, int take, CancellationToken cancellationToken);

    /// <summary>Ids of the assets that replace any of <paramref name="assetIds"/> (lineage, newest relation per original).</summary>
    Task<IReadOnlyDictionary<Guid, Guid>> GetReplacedByAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken cancellationToken);

    /// <summary>True when another pickup item already carries this approved replacement serial.</summary>
    Task<bool> IsReplacementSerialApprovedAsync(string manufacturer, string serialNumber, CancellationToken cancellationToken);

    // ---- quotations and disaster claims
    Task<IReadOnlyList<ServiceQuotation>> ListQuotationsAsync(Guid requestId, bool track, CancellationToken cancellationToken);
    Task<ServiceQuotation?> FindQuotationAsync(Guid quotationId, bool track, CancellationToken cancellationToken);

    /// <summary>One page of money received but not applied (newest first, id tie-breaker), with the total.</summary>
    Task<(IReadOnlyList<Payments.UnappliedPayment> Rows, int Total)> PageUnappliedPaymentsAsync(int skip, int take, CancellationToken cancellationToken);

    /// <summary>One page of Sales tasks (oldest first, id tie-breaker): statuses (null = any) and owner (null = any) filtered in SQL, with the total.</summary>
    Task<(IReadOnlyList<SalesTask> Rows, int Total)> PageTasksAsync(IReadOnlyCollection<string>? statuses, Guid? assignedSalesUserId, int skip, int take,
        CancellationToken cancellationToken);

    /// <summary>One page of a technician's non-cancelled visits (by start, id tie-breaker) and the total.</summary>
    Task<(IReadOnlyList<ServiceVisit> Rows, int Total)> PageVisitsForTechnicianAsync(Guid technicianUserId, int skip, int take, CancellationToken cancellationToken);

    /// <summary>Catalog products by id (deleted ones excluded), as the quotation pricing sees them.</summary>
    Task<IReadOnlyDictionary<Guid, Quotations.CatalogProductSnapshot>> GetCatalogProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);
    /// <summary>ISSUED / ACCEPTED quotations whose validity ended before <paramref name="nowUtc"/> (for the worker).</summary>
    Task<IReadOnlyList<ServiceQuotation>> ListExpiredOpenQuotationsAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken);

    Task<DisasterClaim?> FindClaimForRequestAsync(Guid requestId, bool track, CancellationToken cancellationToken);

    // ---- catalog and purchases
    Task<IReadOnlyList<WarrantyOption>> ListWarrantyOptionsAsync(string? kind, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<ServicePackage>> ListPackagesAsync(string? kind, bool activeOnly, CancellationToken cancellationToken);
    Task<ServicePackage?> FindPackageAsync(Guid packageId, bool track, CancellationToken cancellationToken);
    Task<ServiceSubscription?> FindSubscriptionAsync(Guid subscriptionId, bool track, CancellationToken cancellationToken);

    // ---- per-panel coverage (2026-11-25)
    Task<IReadOnlyList<ServiceCoverageAllocation>> ListCoverageAllocationsForContractAsync(Guid contractId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ServiceCoverageAllocation>> ListCoverageAllocationsAsync(IReadOnlyCollection<Guid> subscriptionIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<CustomerContracts.ContractServicePackage>> ListContractServicePackagesAsync(Guid contractId, bool track, CancellationToken cancellationToken);
    Task<CustomerContracts.ContractServicePackage?> FindContractServicePackageAsync(Guid commitmentId, bool track, CancellationToken cancellationToken);
    /// <summary>Bundled package commitments (newest first), optionally of one status, with the total count.</summary>
    Task<(IReadOnlyList<CustomerContracts.ContractServicePackage> Rows, int Total)> PageContractServicePackagesAsync(string? status, int skip, int take,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<ServiceSubscription>> ListSubscriptionsForContractAsync(Guid contractId, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<ServiceSubscription>> ListSubscriptionsForCustomerAsync(Guid customerUserId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ServiceSubscription>> ListSubscriptionsByStatusAsync(IReadOnlyCollection<string> statuses, CancellationToken cancellationToken);

    // ---- sales queue, history (money that PayOS confirmed but that could not be applied is kept as UnappliedPayment rows; see AfterSalesPaymentSettlement)
    Task<IReadOnlyList<SalesTask>> ListTasksAsync(string? status, Guid? assignedSalesUserId, CancellationToken cancellationToken);
    Task<SalesTask?> FindTaskAsync(Guid taskId, bool track, CancellationToken cancellationToken);
    Task<SalesTask?> FindOpenTaskAsync(Guid? requestId, string taskType, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<AfterSalesEvent>> ListEventsAsync(string subjectType, Guid subjectId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AfterSalesNotification>> ListNotificationsAsync(Guid recipientUserId, CancellationToken cancellationToken);

    /// <summary>One page of the recipient's notifications (newest first, id as tie-breaker) and their total.</summary>
    Task<(IReadOnlyList<AfterSalesNotification> Rows, int Total)> PageNotificationsAsync(Guid recipientUserId, int skip, int take, CancellationToken cancellationToken);
    /// <summary>One notification of <paramref name="recipientUserId"/>; null when it does not exist or belongs to someone else.</summary>
    Task<AfterSalesNotification?> FindNotificationAsync(Guid notificationId, Guid recipientUserId, bool track, CancellationToken cancellationToken);

    // ---- payments seen from after-sales
    Task<PaymentAttempt?> FindPaymentAttemptAsync(Guid attemptId, CancellationToken cancellationToken);
    // ---- users
    Task<bool> IsActiveUserWithRoleAsync(Guid userId, string roleCode, CancellationToken cancellationToken);
    Task<IReadOnlyList<Guid>> ListActiveUserIdsWithRoleAsync(string roleCode, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<Guid, string>> GetUserNamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    /// <summary>Row locks on technician profiles (same order and table as installation and survey scheduling; PostgreSQL only).</summary>
    Task LockTechniciansAsync(IEnumerable<Guid> technicianUserIds, CancellationToken cancellationToken);

    /// <summary>Row lock on the contract, so two terms of one installation are never computed at the same time (PostgreSQL only).</summary>
    Task LockContractAsync(Guid contractId, CancellationToken cancellationToken);

    void Add<TEntity>(TEntity entity) where TEntity : class;
}

/// <summary>Raw numbers for one dashboard period (implemented in Infrastructure with plain EF queries).</summary>
public interface IAfterSalesReportQueries
{
    /// <param name="zone">Business time zone (warranty end dates are calendar months in local time).</param>
    Task<DashboardNumbers> GetNumbersAsync(DashboardFilter filter, DateTimeOffset fromUtc, DateTimeOffset toUtc, DateTimeOffset nowUtc, TimeZoneInfo zone,
        CancellationToken cancellationToken);
}

public sealed record DashboardFilter(Guid? OperationalZoneId, string? ServiceType, string? Status);

/// <summary>
/// Metrics of one period [from, to). Collections are verified money (PayOS, or CASH confirmed by a Manager/Admin) by transaction time. The
/// category amounts count only money APPLIED to its item (a SETTLED line of a PAID attempt, or a PAID contract-only attempt without lines), split
/// per line so a combined checkout is never counted twice. Money received but not applied (a second payment of an already paid contract, a wrong
/// amount, a package paid after its deadline) is <see cref="CollectedUnapplied"/>: it is never revenue of a contract or a package.
/// Gross = applied + unapplied (there is no refund figure: SmartSolar does not refund in the application).
/// </summary>
public sealed record DashboardNumbers(
    int TotalCustomers, int NewCustomers, int InstallationProjects, int CompletedInstallations, int ActiveInstallationWarranties,
    int ReportedFaultRequests, int CompletedRepairs, int CompletedMaintenanceVisits,
    int ActiveDisasterSubscriptions, int PackagePurchases, int ActiveTechnicians, int TechnicianServiceVisits,
    decimal CollectedContracts, decimal CollectedPackages, decimal CollectedServices, decimal CollectedUnapplied = 0)
{
    public decimal CollectedTotal => CollectedContracts + CollectedPackages + CollectedServices + CollectedUnapplied;
}
