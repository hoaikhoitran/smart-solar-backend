using SmartSolar.Modules.Common.Notifications;
using SmartSolar.Modules.Common.Persistence;

namespace SmartSolar.Modules.Installations;

/// <param name="PaymentPlan">Non-null for a 30/70 contract (ready for installation once SIGNED by both parties with its deposit paid; 100% is not required).</param>
public sealed record PaidContractSource(Guid ContractId, string ContractNumber, string Status, Guid SurveyRequestId, Guid CustomerUserId,
    Guid PropertySiteId, decimal? Latitude, decimal? Longitude, decimal TotalAmount, DateTimeOffset? PaidAt, string? PaymentPlan = null,
    string? TechnicalReviewStatus = null, DateTimeOffset? DepositPaidAt = null)
{
    /// <summary>A contract under the review lifecycle (signed in the app): its survey must also be complete with its conditions confirmed before the start.</summary>
    public bool IsV3 => TechnicalReviewStatus is not null;

    public bool ReadyForInstallation => CustomerContracts.ContractStatuses.IsReadyForInstallation(Status, PaymentPlan, TechnicalReviewStatus, DepositPaidAt);
}

/// <summary>Where the work happens and whom to contact (shown to the responsible technician and staff only).</summary>
public sealed record InstallationSiteInfo(Guid PropertySiteId, string PropertyName, string Province, string? District, string? Ward, string? StreetLine,
    decimal? Latitude, decimal? Longitude, string CustomerName, string? CustomerPhone);

/// <summary>The catalog facts an installed asset is checked against.</summary>
/// <param name="Brand">The catalog manufacturer (brand) the installed device must carry (2026-12-14).</param>
/// <param name="Model">The catalog model, when the catalog states one.</param>
public sealed record AssetCatalogProduct(Guid ProductId, string ProductType, int? WarrantyMonths, string? Brand = null, string? Model = null);

/// <summary>A SOLAR_PANEL or INVERTER product and its quantity in the contract's accepted quotation.</summary>
public sealed record ContractedEquipment(Guid ProductId, string ProductType, string Name, decimal Quantity);

/// <summary>
/// One immutable line of the quotation the contract was signed on, with its catalog product's type (null for a line without a product).
/// <paramref name="InCatalog"/>: the product still exists (not deleted) and can be named by a new registration; <paramref name="CatalogWarrantyMonths"/>
/// is then the warranty a registration would copy.
/// </summary>
public sealed record ContractedLineSource(int LineNumber, Guid? ProductId, string? ProductType, string? Sku, string Name, string? Brand, string? Model, string Unit,
    decimal Quantity, bool InCatalog, int? CatalogWarrantyMonths);

/// <summary>The contract, the exact quotation version it was signed on (<c>customer_contract.quotation_id</c>) and that quotation's lines.</summary>
public sealed record ContractedEquipmentSource(Guid ContractId, string ContractNumber, Guid QuotationId, int QuotationVersion, string QuoteNumber,
    IReadOnlyList<ContractedLineSource> Lines);

/// <summary>
/// A SIGNED or PAID contract as the installation schedule sees it. <see cref="SurveyTechnicianUserId"/> = the technician of the request's
/// latest COMPLETED on-site survey report (the technician responsible for agreeing the installation date); null when there is none.
/// </summary>
/// <param name="Prepaid">The contract was created from an installation quotation whose payment was verified (technician-led flow): paid before it was
/// signed. Such a contract can be scheduled at once; its schedule is confirmed when the signed contract becomes PAID.</param>
/// <param name="PaymentPlan">Non-null for a 30/70 contract: schedulable once its deposit is verified, confirmed when it is signed by both parties.</param>
/// <param name="DepositPaidAt">Business V4: when the deposit was settled (both parties sign before the deposit, so SIGNED alone does not mean the deposit is in).</param>
public sealed record ScheduleContractInfo(Guid ContractId, string ContractNumber, string Status, Guid SurveyRequestId, Guid CustomerUserId, Guid PropertySiteId,
    Guid? SurveyTechnicianUserId, string PropertyName, string CustomerName, bool Prepaid = false, string? PaymentPlan = null, string? TechnicalReviewStatus = null,
    DateTimeOffset? DepositPaidAt = null)
{
    /// <summary>Explicit readiness (never "status == PAID"): legacy PAID, or a 30/70 contract SIGNED with its deposit paid, or PAID.</summary>
    public bool ReadyForInstallation => CustomerContracts.ContractStatuses.IsReadyForInstallation(Status, PaymentPlan, TechnicalReviewStatus, DepositPaidAt);

    /// <summary>A 30/70 contract whose deposit is paid (deposit-first contracts: AWAITING_SIGNATURE onwards; Business V4: the recorded deposit time).</summary>
    public bool DepositPaid => PaymentPlan is not null && (Status is CustomerContracts.ContractStatuses.AwaitingSignature or CustomerContracts.ContractStatuses.Paid
        || DepositPaidAt is not null || (Status == CustomerContracts.ContractStatuses.Signed && TechnicalReviewStatus is null));
}

/// <summary>Catalog facts of a product, deleted ones included (<paramref name="InCatalog"/> false), for material records and their views.</summary>
public sealed record CatalogProductSummary(Guid ProductId, string ProductType, string? Sku, string Name, string? Brand, string? Model, string Unit, bool InCatalog);

public interface IInstallationUnitOfWork : ITransactionalUnitOfWork, IInAppNotificationWriter
{
    // ---- Installation schedule proposals (technician-agreed dates) ----
    Task<ScheduleContractInfo?> GetScheduleContractAsync(Guid contractId, CancellationToken cancellationToken);

    /// <summary>SIGNED / PAID contracts whose latest completed on-site survey was done by the technician.</summary>
    Task<IReadOnlyList<ScheduleContractInfo>> ListScheduleContractsForTechnicianAsync(Guid technicianUserId, CancellationToken cancellationToken);
    Task<InstallationProject?> FindProjectByContractAsync(Guid contractId, CancellationToken cancellationToken);
    Task<InstallationScheduleProposal?> GetLiveProposalAsync(Guid contractId, bool track, CancellationToken cancellationToken);
    Task<InstallationScheduleProposal?> FindProposalAsync(Guid proposalId, bool track, CancellationToken cancellationToken);

    /// <summary>Proposals filtered by contract, technician, customer and status (each null = any); newest first.</summary>
    Task<IReadOnlyList<InstallationScheduleProposal>> ListProposalsAsync(Guid? contractId, Guid? technicianUserId, Guid? customerUserId, string? status,
        CancellationToken cancellationToken);

    /// <summary>PLANNED proposals whose contract is PAID (to be confirmed).</summary>
    Task<IReadOnlyList<Guid>> ListContractsWithPlannedProposalAndPaidAsync(int limit, CancellationToken cancellationToken);

    /// <summary>PLANNED proposals whose start has passed while the contract is not PAID yet.</summary>
    Task<IReadOnlyList<Guid>> ListExpiredPlannedProposalIdsAsync(DateTimeOffset nowUtc, int limit, CancellationToken cancellationToken);

    /// <summary>Live schedules (PLANNED / CONFIRMED / RESCHEDULE_REQUIRED) of the technician on other contracts overlapping [startsAt, endsAt).</summary>
    Task<IReadOnlyList<InstallationScheduleProposal>> ListOverlappingLiveProposalsAsync(Guid technicianUserId, Guid exceptContractId, DateTimeOffset startsAt,
        DateTimeOffset endsAt, CancellationToken cancellationToken);

    /// <summary>Row lock on the contract (PostgreSQL only): serialises every schedule write and confirmation of one contract.</summary>
    Task LockContractAsync(Guid contractId, CancellationToken cancellationToken);

    Task<PaidContractSource?> GetContractAsync(Guid contractId, CancellationToken cancellationToken);

    /// <summary>PAID contracts without any installation project (a cancelled project still counts: one project per contract).</summary>
    Task<IReadOnlyList<PaidContractSource>> ListPaidContractsWithoutProjectAsync(CancellationToken cancellationToken);
    Task<InstallationProject?> FindProjectAsync(Guid projectId, bool track, CancellationToken cancellationToken);

    /// <summary>The survey request's latest on-site survey assessment (the start needs it FEASIBLE).</summary>
    Task<CustomerContracts.SurveyConclusion?> GetSurveyConclusionAsync(Guid surveyRequestId, CancellationToken cancellationToken);

    /// <summary>Verified on-site survey attachments of the request: reusable as checklist documents (no duplicate upload).</summary>
    Task<IReadOnlyList<SurveyEvidenceRef>> ListSurveyEvidenceAsync(Guid surveyRequestId, CancellationToken cancellationToken);
    Task<IReadOnlyList<InstallationProject>> ListProjectsAsync(string? status, CancellationToken cancellationToken);

    /// <summary>One page of projects (newest first, id as tie-breaker), status filtered in SQL, with the total.</summary>
    Task<(IReadOnlyList<InstallationProject> Rows, int Total)> PageProjectsAsync(string? status, int skip, int take, CancellationToken cancellationToken);

    /// <summary>One page of schedules (newest first, id as tie-breaker), status filtered in SQL, with the total.</summary>
    Task<(IReadOnlyList<InstallationScheduleProposal> Rows, int Total)> PageProposalsAsync(string? status, int skip, int take, CancellationToken cancellationToken);

    /// <summary>Projects where the technician has a current (PENDING/ACCEPTED) or COMPLETED assignment.</summary>
    Task<IReadOnlyList<InstallationProject>> ListForTechnicianAsync(Guid technicianUserId, CancellationToken cancellationToken);
    Task<IReadOnlyList<InstallationProject>> ListForCustomerAsync(Guid customerUserId, CancellationToken cancellationToken);
    Task<InstallationSiteInfo?> GetSiteAsync(Guid propertySiteId, Guid customerUserId, CancellationToken cancellationToken);

    Task<IReadOnlyList<InstallationAssignment>> GetAssignmentsAsync(Guid projectId, bool track, CancellationToken cancellationToken);

    /// <summary>The project's PENDING or ACCEPTED assignment, or null.</summary>
    Task<InstallationAssignment?> GetCurrentAssignmentAsync(Guid projectId, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<InstallationEvidence>> GetEvidenceAsync(Guid projectId, CancellationToken cancellationToken);
    Task<IReadOnlyList<InstallationAcceptance>> GetAcceptancesAsync(Guid projectId, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<InstalledAsset>> GetAssetsAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>The installation's own assets (after-sales replacements excluded) whose catalog warranty has no start yet, tracked for update.</summary>
    Task<IReadOnlyList<InstalledAsset>> ListAssetsWithoutWarrantyStartAsync(Guid projectId, CancellationToken cancellationToken);
    Task<IReadOnlyList<InstallationEvent>> GetEventsAsync(Guid projectId, CancellationToken cancellationToken);
    Task<bool> IsEvidenceFileUsedAsync(Guid fileId, CancellationToken cancellationToken);
    Task<bool> SerialExistsAsync(string manufacturer, string serialNumber, CancellationToken cancellationToken);

    /// <summary>The (manufacturer, serial) pairs of <paramref name="keys"/> already carried by an asset (any project, any status); one query per manufacturer.</summary>
    Task<IReadOnlySet<(string Manufacturer, string SerialNumber)>> FindRegisteredSerialsAsync(IReadOnlyCollection<(string Manufacturer, string SerialNumber)> keys,
        CancellationToken cancellationToken);

    /// <summary>True when another asset (any project, any status) already carries this manufacturer + serial.</summary>
    Task<bool> SerialExistsAsync(string manufacturer, string serialNumber, Guid exceptAssetId, CancellationToken cancellationToken);

    Task<InstalledAsset?> FindAssetAsync(Guid assetId, bool track, CancellationToken cancellationToken);

    /// <summary>
    /// The original device a REPLACEMENT_PURCHASE survey request replaces (2026-12-18; null for every other source): finalized as REPLACED when the purchase's
    /// installation is accepted by the customer.
    /// </summary>
    Task<Guid?> GetReplacementPurchaseOriginAssetAsync(Guid surveyRequestId, CancellationToken cancellationToken);

    /// <summary>
    /// True when anything refers to the asset: a coverage allocation, a service request (suspected asset), a service item, or another asset's
    /// replacement lineage. Such a row is history of a later process and is never corrected or removed by the installation.
    /// </summary>
    Task<bool> IsAssetReferencedAsync(Guid assetId, CancellationToken cancellationToken);

    /// <summary>The contract, its signed quotation version and every line of it (null when the contract does not exist).</summary>
    Task<ContractedEquipmentSource?> GetContractedEquipmentSourceAsync(Guid contractId, CancellationToken cancellationToken);

    /// <summary>The customer's selected simulation summary of the survey request (null when none was selected).</summary>
    Task<SimulatedProductionView?> GetSelectedSimulationAsync(Guid surveyRequestId, CancellationToken cancellationToken);

    /// <summary>Catalog facts of the given products that are not deleted (type and manufacturer warranty); missing ids are absent.</summary>
    /// <summary>Panels and inverters of the accepted quotation the contract was made from (its lines are immutable since issue).</summary>
    Task<IReadOnlyList<ContractedEquipment>> GetContractedEquipmentAsync(Guid contractId, CancellationToken cancellationToken);

    /// <summary>The accepted quotation the contract was made from.</summary>
    Task<Guid> GetContractQuotationIdAsync(Guid contractId, CancellationToken cancellationToken);

    /// <summary>The project's CUSTOMER_APPROVAL_PENDING or APPROVED substitution (at most one: partial unique index).</summary>
    Task<EquipmentSubstitution?> GetActiveSubstitutionAsync(Guid projectId, bool track, CancellationToken cancellationToken);

    Task<IReadOnlyList<EquipmentSubstitution>> ListSubstitutionsAsync(Guid projectId, CancellationToken cancellationToken);

    Task<IReadOnlyList<EquipmentSubstitutionItem>> GetSubstitutionItemsAsync(IReadOnlyCollection<Guid> substitutionIds, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, AssetCatalogProduct>> GetAssetProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<Guid, string>> GetUserNamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
    Task<ZoneSummary?> GetZoneSummaryAsync(Guid zoneId, CancellationToken cancellationToken);

    /// <summary>Same technician-profile row lock as every survey booking/acceptance/assignment (sorted ids; PostgreSQL only).</summary>
    Task LockTechniciansAsync(IEnumerable<Guid> technicianUserIds, CancellationToken cancellationToken);

    void Add<TEntity>(TEntity entity) where TEntity : class;

    void Remove<TEntity>(TEntity entity) where TEntity : class;

    // ---- Actual material consumption and request idempotency (2026-12-01) ----
    Task<IReadOnlyList<InstallationMaterialUsage>> GetMaterialUsagesAsync(Guid projectId, CancellationToken cancellationToken);
    Task<InstallationMaterialUsage?> FindMaterialUsageAsync(Guid usageId, bool track, CancellationToken cancellationToken);
    Task<InstallationMaterialUsage?> FindMaterialUsageAsync(Guid projectId, Guid productId, CancellationToken cancellationToken);

    /// <summary>Catalog facts of the given products, deleted ones included; missing ids are absent.</summary>
    Task<IReadOnlyDictionary<Guid, CatalogProductSummary>> GetProductSummariesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);

    Task<InstallationRequestKey?> FindRequestKeyAsync(Guid actorUserId, Guid projectId, string operation, string key, CancellationToken cancellationToken);
}

/// <summary>An on-site survey attachment usable as a checklist document.</summary>
public sealed record SurveyEvidenceRef(Guid FileId, string Category, string? Caption, DateTimeOffset AddedAt);
