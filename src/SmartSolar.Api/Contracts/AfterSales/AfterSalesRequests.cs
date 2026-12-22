namespace SmartSolar.Api.Contracts.AfterSales;

// ---- Customer
public sealed record CreateFaultRequest(Guid ProjectId, string? Description, Guid? SuspectedAssetId, IReadOnlyList<Guid>? EvidenceFileIds,
    Guid? WarrantySourceRequestId, string? DisasterType, DateTimeOffset? IncidentOccurredAt);
public sealed record ReasonRequest(string? Reason);
public sealed record CompletionDecisionRequest(bool Accept, string? Reason, IReadOnlyList<Guid>? EvidenceFileIds);
public sealed record ReconsiderationRequest(string? Note, IReadOnlyList<Guid>? EvidenceFileIds);
public sealed record FaultFromMaintenanceRequest(string? Description);
public sealed record PreferredTimeRequest(DateTimeOffset PreferredStartsAt, string? Note);
/// <summary>One-time maintenance. <c>inspectionRequired</c> (default true): inspection + technician pricing; false: legacy Sales pricing without inspection.</summary>
public sealed record OneTimeMaintenanceRequest(Guid ProjectId, DateTimeOffset PreferredStartsAt, string? Note, bool? InspectionRequired = null);
/// <summary>
/// Buys packages for a contract. <c>paymentMethod</c>: <c>ONLINE</c> (default, PayOS checkout) or <c>CASH</c> (only with <c>includeContract: true</c>:
/// one cash payment for the installation and the packages, confirmed by a Manager/Admin with <c>POST /api/contracts/{id}/payments/cash/confirm</c>).
/// </summary>
/// <param name="Quantity">PER_PANEL packages only: panel units. Omitted (no targetAssets) = every eligible panel of the contract; a lower quantity needs
/// targetAssets; must equal Σ targetAssets units when both are given.</param>
/// <param name="TargetAssets">PER_PANEL packages only: the covered panel rows and units (eligible panels only; a lot without serials is covered whole).</param>
/// <param name="RenewsSubscriptionId">PER_PANEL renewal of a per-panel term in force (one package).</param>

public sealed record PurchaseRequest(
    Guid ContractId,
    Guid? DisasterPackageId,
    bool IncludeContract,
    string? PaymentMethod = null,
    int? Quantity = null,
    IReadOnlyList<PurchaseTargetAssetRequest>? TargetAssets = null,
    Guid? RenewsSubscriptionId = null,
    Guid? WarrantyExtensionPackageId = null,
    string? OffSiteDisclosureToken = null,
    bool OffSiteDisclosureAcknowledged = false);

public sealed record PurchaseTargetAssetRequest(Guid AssetId, int Units);

/// <summary>Customer: the panels whose off-site disclosure is requested (null / empty = every operational panel of the contract).</summary>
public sealed record PackageDisclosureRequest(IReadOnlyList<Guid>? AssetIds);

/// <summary>Customer: acknowledges the disclosure (token) of exactly these panels; <c>acknowledged</c> must be true (never preselected by the client).</summary>
public sealed record PackageDisclosureAcknowledgementRequest(IReadOnlyList<Guid>? AssetIds, string? DisclosureToken, bool Acknowledged);

/// <summary>
/// Technician order of ONE per-panel package for the installation's customer (2026-12-12): disaster protection or warranty extension. Quantity / targetAssets as
/// in <see cref="PurchaseRequest"/>; paymentMethod ONLINE (PayOS link for the customer) or CASH (confirmed by the technician).
/// </summary>
public sealed record TechnicianPackageOrderRequest(Guid? DisasterPackageId, Guid? WarrantyExtensionPackageId, string? PaymentMethod = null, int? Quantity = null,
    IReadOnlyList<PurchaseTargetAssetRequest>? TargetAssets = null, Guid? RenewsSubscriptionId = null);

// ---- Technician
public sealed record VisitResponseRequest(bool Accept, string? Reason);
public sealed record EvidenceRequest(Guid FileId, string? Caption);
/// <param name="FaultCode">Registered fault code (Business V3); <paramref name="Unresolved"/> = true instead for a fault missing from the catalog.</param>
public sealed record DiagnosedItemRequest(Guid? AssetId, string? Description, string? Diagnosis, string? RequiredParts, string? FaultCode = null,
    bool Unresolved = false, string? ObservedCondition = null, string? Cause = null, string? RepairMethod = null);
/// <param name="StayOnSite">Keep the visit open to repair during the same visit once the work is authorized.</param>
public sealed record InspectionReportRequest(string? Report, bool NoFaultFound, IReadOnlyList<DiagnosedItemRequest>? Items, bool StayOnSite = false);
/// <summary>"Bắt đầu làm": <paramref name="EstimatedMinutes"/> is deprecated (2026-12-14) — optional and ignored; only <paramref name="PartsAvailable"/> is used.</summary>
public sealed record ContinueRepairRequest(int? EstimatedMinutes, bool PartsAvailable);
public sealed record FinishOnSiteRequest(string? Note);
public sealed record ItemResultRequest(Guid ItemId, string? WorkResult, string? PartsUsed);
public sealed record ReplacementRequest(Guid ReplacedAssetId, string? Manufacturer, string? Model, string? SerialNumber, string? Specifications, Guid? ProductId = null);
public sealed record WorkReportRequest(string? Report, IReadOnlyList<ItemResultRequest>? Results, IReadOnlyList<ReplacementRequest>? Replacements, string? FindingNote);
public sealed record AbsenceRequest(string? Note);

// ---- Sales
public sealed record QuotationLineRequest(Guid? ItemId, string? Description, decimal PartsAmount, decimal LaborAmount, decimal TransportAmount = 0);
public sealed record IssueQuotationRequest(IReadOnlyList<QuotationLineRequest>? Lines, int? RepairWarrantyMonths, string? Note);

/// <summary>Technician quotation: per diagnosed item, the catalog products (parts and priced labor) and quantities. No amount is accepted.</summary>
public sealed record TechnicianQuotationRequest(IReadOnlyList<TechnicianQuotationLineRequest>? Lines, int? RepairWarrantyMonths, string? Note);
public sealed record TechnicianQuotationLineRequest(Guid? ItemId, IReadOnlyList<QuotationComponentRequest>? Components, string? Description,
    IReadOnlyList<CustomComponentRequest>? CustomComponents = null);
public sealed record CustomComponentRequest(string? Name, decimal? Quantity, decimal? UnitPrice, string? Kind);
public sealed record QuotationComponentRequest(Guid? ProductId, decimal? Quantity);
public sealed record FollowUpRequest(DateTimeOffset ContactedAt, string? Result, string? Note, string? Outcome);

// ---- Manager
public sealed record ScheduleVisitRequest(Guid TechnicianUserId, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, string? Reason, int ExpectedRevision,
    bool CrossZoneAuthorized = false, bool CompanyCaused = false, bool AfterHoursAuthorized = false);
public sealed record CoverageDecisionRequest(Guid ItemId, string? Coverage, string? Reason, string? RepairMethod = null);
/// <param name="ExpectedRevision">The request revision the decision was reviewed on; required when an item has a structured diagnosis (Business V3).</param>
public sealed record CoverageRequest(IReadOnlyList<CoverageDecisionRequest>? Decisions, int? ExpectedRevision = null);
public sealed record DuplicateRequest(Guid OriginalRequestId, string? Reason);
public sealed record DisputeReviewRequest(bool RequireRework, string? Note);
/// <summary>Approval cancels unpaid work only; paid work answers 409 AFTER_SALES_PAID_CANCELLATION_UNSUPPORTED (refunds are not handled in this system).</summary>
public sealed record CancellationDecisionRequest(bool Approve, string? Note);
public sealed record StopWorkRequest(string? Reason);
public sealed record AssetCorrectionRequest(string? Manufacturer, string? Model, string? SerialNumber, string? PositionCode, string? Specifications, string? Reason);
/// <summary>Only a rejection is possible: a paid package cannot be cancelled: SmartSolar does not refund in the application (409 AFTER_SALES_PAID_CANCELLATION_UNSUPPORTED).</summary>
public sealed record PackageCancellationDecisionRequest(bool Approve, string? Note);
public sealed record AssignTaskRequest(Guid SalesUserId, string? Reason);

// ---- Admin
/// <summary>
/// Cover picture: <c>imageUrl</c> (https link, or the stored address of an earlier upload) or <c>imageFileId</c> (a VERIFIED PACKAGE_IMAGE file the
/// caller uploaded; the API stores its public address). Both empty = no picture.
/// </summary>
public sealed record PackageRequest(string? Kind, string? Name, string? Description, decimal Price, int DurationMonths,
    IReadOnlyList<string>? CoveredDisasterTypes, decimal? CoveragePercent, decimal? PerIncidentLimit, decimal? TermLimit, bool IsActive, int Revision = 0,
    string? ImageUrl = null, Guid? ImageFileId = null, string? PricingUnit = null);
public sealed record WarrantyOptionRequest(string? Kind, int Months, bool IsActive, bool IsDefault);

/// <summary>Verified manufacturer-warranty activation: ISO 8601 date with offset, a verified PROJECT_DOCUMENT file, and a reason.</summary>
public sealed record WarrantyActivationRequest(string? ActivatedAt, Guid? EvidenceFileId, string? Reason);

/// <summary>On-site decision on a technician after-sales quotation: decision AGREED or DECLINED (note required for DECLINED).</summary>
public sealed record ServiceOnSiteDecisionRequest(string? Decision, string? Note);

/// <summary>Payment opened on site by the technician: method ONLINE (PayOS QR) or CASH.</summary>
public sealed record ServicePaymentMethodRequest(string? Method);

/// <summary>The customer confirmed the work on site: note required; optional verified SERVICE_EVIDENCE file ids (≤ 10).</summary>
public sealed record OnSiteCompletionRequest(string? Note, IReadOnlyList<Guid>? EvidenceFileIds);

// ---- off-site warranty and repair (2026-12-08)
public sealed record PickupItemRequest(Guid AssetId, Guid ServiceItemId, string? PhysicalCondition, string? ReportedFault, Guid? EquipmentPhotoFileId,
    Guid? SerialLabelPhotoFileId);
public sealed record CreatePickupRequest(string? DestinationType, string? DestinationName, DateTimeOffset? ExpectedReturnAt, string? Notes, bool TechnicianAcknowledged,
    IReadOnlyList<PickupItemRequest>? Items);
public sealed record PickupAcknowledgementRequest(string? Note);
public sealed record ReturnVerificationRequest(string? ReturnedSerialNumber, Guid? ReturnPhotoFileId, Guid? SerialLabelPhotoFileId, string? Note);
public sealed record OffSiteOutcomeRequest(string? RepairOutcome, DateTimeOffset? ReceivedBackAt, string? Note, Guid? EvidenceFileId = null, string? OriginalDisposition = null);
public sealed record DeviceIdentificationRequest(Guid LotAssetId, string? SerialNumber, Guid? DevicePhotoFileId, Guid? SerialLabelPhotoFileId);
public sealed record SerialCheckRequest(string? SerialNumber, string? Manufacturer);

/// <summary>On-site damaged device record (2026-12-18): serial read on the device, its diagnosed item, condition, cause and photos of this visit.</summary>
public sealed record DamagedDeviceRequest(string? SerialNumber, Guid? ItemId, string? PhysicalCondition, string? Reason, IReadOnlyList<Guid>? EvidenceIds);

/// <summary>
/// The customer agreed to buy a new device for the damaged one (<c>customerAgreed</c> must be true). <c>changesRequired</c> (required since 2026-12-21):
/// <c>[]</c> when, from your diagnosis, the replacement needs no structural, electrical or configuration change (the original installation's survey is
/// reused); otherwise the STRUCTURAL / ELECTRICAL / CONFIGURATION changes, and the replacement needs a new installation survey instead.
/// </summary>
public sealed record OnSiteReplacementPurchaseRequest(Guid? ItemId, bool CustomerAgreed, string? Note, IReadOnlyList<string>? ChangesRequired = null);

/// <summary>Replacement purchase of an irreparable off-site device: <c>changesRequired</c> as for the on-site purchase (required since 2026-12-21).</summary>
public sealed record ReplacementPurchaseRequest(IReadOnlyList<string>? ChangesRequired);

/// <summary>The customer declined the replacement purchase offered on site.</summary>
public sealed record ReplacementPurchaseDeclineRequest(Guid? ItemId, string? Reason);
public sealed record OffSiteTrackingRequest(string? ManufacturerReference, DateTimeOffset? ExpectedReturnAt, int ExpectedRevision);
public sealed record ReplacementApprovalRequest(string? Manufacturer, string? Model, string? SerialNumber, string? Specifications, string? Reason, Guid? EvidenceFileId,
    Guid? ProductId = null, bool? ReadyForReturn = null);
