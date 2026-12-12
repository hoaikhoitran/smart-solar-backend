namespace SmartSolar.Api.Contracts.InstallationWorkflow;

/// <summary>
/// Assign / reassign / reschedule the responsible technician. Times are ISO-8601 instants with offset (UTC+7 in practice).
/// <c>reason</c> is required when the project already has a technician or has started. <c>expectedRevision</c> is the project revision.
/// A technician outside the site's operational zone (candidates flagged <c>crossZone</c>) needs <c>crossZoneAuthorized</c> = true and a
/// <c>reason</c> (recorded as a cross-zone authorization); otherwise 409 CROSS_ZONE_AUTHORIZATION_REQUIRED.
/// </summary>
public sealed record AssignTechnicianRequest(Guid TechnicianUserId, DateTimeOffset? ScheduledStartsAt, DateTimeOffset? ScheduledEndsAt, string? Reason, int? ExpectedRevision,
    bool? CrossZoneAuthorized = null);

public sealed record CancelInstallationRequest(string? Reason, int? ExpectedRevision);

/// <summary>Manager/Admin returns a completion report waiting for the customer to rework: <c>reason</c> required (≤500).</summary>
public sealed record ReturnToReworkRequest(string? Reason, int? ExpectedRevision);

/// <summary>Manager approval of the installed equipment's differences from the contract (reason required).</summary>
public sealed record SubstitutionApprovalRequest(string? Reason, int? ExpectedRevision);

public sealed record ChecklistRequest(int Revision, bool IsRequired, string? Status, Guid? EvidenceFileId, string? Note);

/// <summary>Technician accept: <c>expectedRevision</c> is optional.</summary>
public sealed record AcceptAssignmentRequest(int? ExpectedRevision);

public sealed record DeclineAssignmentRequest(string? Reason, int? ExpectedRevision);

public sealed record EvidenceRequest(Guid FileId, string? Caption);

/// <summary>
/// One serialised device (<c>serialNumber</c> set, <c>quantity</c> omitted or 1) or one lot of identical units of a catalog product confirmed by
/// count (<c>serialNumber</c> omitted, <c>productId</c> and <c>quantity</c> 1–10000 required). Serial numbers are never invented for a lot.
/// </summary>
public sealed record AssetRequest(string? AssetType, Guid? ProductId, string? Manufacturer, string? Model, string? SerialNumber, string? PositionCode, int? WarrantyMonths,
    int? Quantity = null);

public sealed record AssetsRequest(IReadOnlyList<AssetRequest>? Assets);

/// <summary>A continuous serial range: prefix + zero-padded numbers from start to end (same number of digits) + optional suffix.</summary>
public sealed record SerialRangeRequest(string? Prefix, string? Start, string? End, string? Suffix);

/// <summary>Bulk registration of serialised devices of one product: <c>serialNumbers</c> (explicit list) or <c>range</c>, not both.</summary>
public sealed record SerialBatchRequest(string? AssetType, Guid? ProductId, string? Manufacturer, string? Model, IReadOnlyList<string>? SerialNumbers,
    SerialRangeRequest? Range, string? PositionCode);

/// <summary>
/// Correction of one registered installation asset: the asset's full new values with the same rules as one registration entry, the project
/// <c>revision</c> the client read (required; 409 INSTALLATION_STALE_REVISION when it changed) and the <c>reason</c> (required, ≤ 300).
/// <c>warrantyMonths</c> stays catalog-governed: omit it.
/// </summary>
/// <summary>First record of a material's actual consumption: project <c>revision</c>, catalog <c>productId</c>, <c>quantity</c> ≥ 0 (≤ 3 decimals), optional <c>note</c> (≤ 300).</summary>
public sealed record MaterialUsageRequest(int? Revision, Guid? ProductId, decimal? Quantity, string? Note);

/// <summary>Correction of a recorded material consumption: project <c>revision</c>, new <c>quantity</c> ≥ 0 (≤ 3 decimals), <c>reason</c> (required, ≤ 300).</summary>
public sealed record MaterialCorrectionRequest(int? Revision, decimal? Quantity, string? Reason);

public sealed record AssetCorrectionRequest(int? Revision, string? AssetType, Guid? ProductId, string? Manufacturer, string? Model, string? SerialNumber,
    string? PositionCode, int? Quantity, int? WarrantyMonths, string? Reason);

public sealed record CompletionReportRequest(string? CompletionReport, int? ExpectedRevision);

/// <summary>decision: ACCEPT or REQUEST_REWORK (reason required).</summary>
/// <summary>
/// Manager/Admin internal acceptance of a reported completion: <c>note</c> = basis of the acceptance (required, ≤ 500), <c>evidenceFileId</c> = optional
/// VERIFIED PROJECT_DOCUMENT (e.g. handover minutes signed on site).
/// </summary>
/// <summary>Customer acceptance: ACCEPT, REQUEST_REWORK or REJECT (reason required for the last two).</summary>
public sealed record CustomerAcceptanceRequest(string? Decision, string? Reason, IReadOnlyList<Guid>? EvidenceFileIds, int? ExpectedRevision);

/// <summary>
/// The installation date the technician agreed with the customer. <c>technicianUserId</c> is used only for a Manager/Admin; <c>reason</c> is
/// required to change an existing schedule; <c>expectedRevision</c> = the live schedule's revision (optional).
/// </summary>
public sealed record InstallationScheduleRequest(DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, string? CustomerAgreementNote, string? Reason,
    int? ExpectedRevision, Guid? TechnicianUserId = null);

public sealed record InstallationScheduleReasonRequest(string? Reason);

public sealed record InstallationScheduleChangeRequest(string? Note);

/// <summary>30/70 plan: ONLINE (PayOS QR / link) or CASH (a Manager/Admin confirms the receipt).</summary>
public sealed record InstallmentPaymentRequest(string? Method);

/// <summary>
/// Technician cash receipt (2026-11-27): the open CASH payment it belongs to, the number on the physical receipt, the technician's VERIFIED
/// PAYMENT_EVIDENCE photo, when the cash was taken (optional, default now; never in the future) and an optional note.
/// </summary>
public sealed record CashReceiptRequest(Guid? PaymentAttemptId, string? ReceiptNumber, Guid? EvidenceFileId, DateTimeOffset? CollectedAt, string? Note);

/// <summary>
/// Business V4: the assigned technician confirms the cash they received for the open CASH payment <c>paymentAttemptId</c>. <c>amount</c> must be exactly
/// the amount due; <c>paymentReference</c> (≤ 100, unique among cash payments) is optional — <c>CASH-{orderCode}</c> when omitted; <c>note</c> ≤ 500.
/// </summary>
public sealed record TechnicianCashConfirmRequest(Guid? PaymentAttemptId, decimal? Amount, string? PaymentReference, string? Note)
{
    public SmartSolar.Modules.Payments.TechnicianCashConfirmation ToInput() => new(Amount ?? 0, PaymentReference, Note);
}

/// <summary>Number of pages of the printed contract (1–50), optional local signing date and note.</summary>
public sealed record StartSignatureSetRequest(int? ExpectedPageCount, DateOnly? SignedOn, string? Note);

/// <summary>A VERIFIED SIGNED_CONTRACT_PAGE file registered by the caller.</summary>
public sealed record SignedPageRequest(Guid? FileId);

public sealed record FinalizeSignatureSetRequest(int? ExpectedRevision);

/// <summary>Collection activity: kind CONTACT | NEGOTIATION | AGREEMENT | NOTE.</summary>
public sealed record CollectionActivityRequest(string? Kind, string? Channel, string? Summary, DateOnly? PromisedPaymentDate, IReadOnlyList<Guid>? EvidenceFileIds,
    int? ExpectedRevision);

public sealed record CollectionDecisionRequest(string? Reason, int? ExpectedRevision);

/// <summary>On-site safety check / start confirmation: the site is safe and matches the survey; a note (required otherwise); up to 10 verified photo ids.</summary>
public sealed record SiteSafetyCheckRequest(bool SiteSafe, bool MatchesSurvey, string? Note, IReadOnlyList<Guid>? EvidenceFileIds)
{
    public SmartSolar.Modules.Installations.SiteSafetyCheckInput ToInput() => new(SiteSafe, MatchesSurvey, Note, EvidenceFileIds);
}
