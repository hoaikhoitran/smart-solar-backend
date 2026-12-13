namespace SmartSolar.Modules.CustomerContracts;

/// <summary>
/// A customer contract created from an ACCEPTED quotation version. Pricing and customer data are
/// immutable snapshots; once issued, the content is fixed and identified by <see cref="CanonicalHash"/>
/// (SHA-256 of the canonical content). The official PDF is generated and uploaded by the frontend,
/// verified by the backend and confirmed by Sales against that hash before the customer sees it.
/// Signing is a hand-signed scan reviewed internally by Sales/Manager — not an electronic signature.
/// </summary>
public sealed class CustomerContract
{
    public Guid Id { get; set; }
    public string ContractNumber { get; set; } = null!;
    public int Version { get; set; }
    public Guid? PreviousContractId { get; set; }
    public Guid QuotationId { get; set; }
    public int QuotationVersion { get; set; }
    public Guid SurveyRequestId { get; set; }
    public Guid CustomerUserId { get; set; }

    /// <summary>
    /// The Sales owner of contracts created by Sales before 2026-11-17 (history). Null for contracts drafted automatically when the customer
    /// accepted a quotation: Manager/Admin prepare, issue and review them.
    /// </summary>
    public Guid? SalesUserId { get; set; }
    public string Status { get; set; } = null!;
    public string Currency { get; set; } = null!;
    public decimal TotalAmount { get; set; }

    /// <summary>
    /// Contracts created from a quotation with bundled per-panel packages (2026-11-25): <see cref="TotalAmount"/> = installation total + packages total.
    /// Both null for every other contract (their total is the installation alone, unchanged).
    /// </summary>
    public decimal? InstallationTotal { get; set; }
    public decimal? ServicePackagesTotal { get; set; }

    /// <summary>Quotation lines and totals (JSON) copied when the contract was created.</summary>
    public string PricingSnapshot { get; set; } = null!;
    public string CustomerSnapshot { get; set; } = null!;
    public string? Terms { get; set; }

    /// <summary>
    /// Installation warranty chosen by Sales from the Admin's options (Flow 3). Part of the issued snapshot and the canonical hash,
    /// so later option changes never apply retroactively. Null for contracts created before the option existed.
    /// </summary>
    public int? WarrantyMonths { get; set; }

    public string? CanonicalHash { get; set; }
    public Guid? OfficialDocumentFileId { get; set; }
    public string? OfficialDocumentSha256 { get; set; }
    public Guid? OfficialDocumentConfirmedByUserId { get; set; }
    public DateTimeOffset? OfficialDocumentConfirmedAt { get; set; }
    public Guid? SignedDocumentFileId { get; set; }
    public string? SignedDocumentSha256 { get; set; }
    public DateTimeOffset? SignedSubmittedAt { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? RejectionReason { get; set; }
    public DateTimeOffset? IssuedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? SignedAt { get; set; }
    public DateTimeOffset? PaidAt { get; set; }

    /// <summary>DISCARDED: when, by which Sales owner and why the never-issued draft was discarded (kept as history, never reactivated).</summary>
    public DateTimeOffset? DiscardedAt { get; set; }
    public Guid? DiscardedByUserId { get; set; }
    public string? DiscardReason { get; set; }
    /// <summary>
    /// Payment plan (2026-11-19): <see cref="PaymentPlans.Deposit30Balance70"/> for contracts created at the on-site agreement (30% before the paper
    /// signature, 70% after the customer's acceptance; see <see cref="ContractInstallment"/>). Null = legacy full payment (100%), unchanged.
    /// </summary>
    public string? PaymentPlan { get; set; }

    /// <summary>Version label of the generated payment / ownership clauses (null for legacy contracts).</summary>
    public string? TermsVersion { get; set; }

    // ---- Contract preparation / review lifecycle (Business V3, simplified by V4 on 2026-12-12: finalize → customer signature → Manager countersignature).
    // Null = contract created before this lifecycle (never forced through it).
    /// <summary><see cref="ContractTechnicalReviewStatuses"/>; when set, the deposit requires APPROVED (= countersigned by the Manager).</summary>
    public string? TechnicalReviewStatus { get; set; }
    /// <summary>Submission round (1 for the first submission, +1 per resubmission after a return).</summary>
    public int TechnicalReviewRound { get; set; }
    public Guid? TechnicalSubmittedByUserId { get; set; }
    public DateTimeOffset? TechnicalSubmittedAt { get; set; }
    public Guid? TechnicalReviewedByUserId { get; set; }
    public DateTimeOffset? TechnicalReviewedAt { get; set; }
    /// <summary>The Manager's reason (mandatory for a return; optional note for an approval).</summary>
    public string? TechnicalReviewReason { get; set; }
    /// <summary>Canonical hash + warranty schedule fingerprint the Manager approved: any material change invalidates the approval.</summary>
    public string? TechnicalApprovedFingerprint { get; set; }
    /// <summary>Contractual particulars the technician supplemented (JSON object of short texts; never prices, quantities or warranty terms).</summary>
    public string? SupplementJson { get; set; }
    /// <summary>The contract revision the Manager approved (signatures bind to it together with the signing-document hash).</summary>
    public int? TechnicalApprovedRevision { get; set; }
    /// <summary>
    /// Business V4: when the 30 % deposit was settled (null = not paid). A payment-plan contract is ready for installation once SIGNED by both parties and
    /// its deposit paid; signing no longer follows the deposit, so the SIGNED status alone does not say the deposit is in.
    /// </summary>
    public DateTimeOffset? DepositPaidAt { get; set; }

    // ---- in-app signing session (Business V3). A withdrawal / confirmed reset starts a new session: the document hash changes, old signatures are history.
    public int SigningSession { get; set; } = 1;
    /// <summary>A company-requested reset of the one-sided in-app signing, waiting for the customer's confirmation (the customer answers this id).</summary>
    public Guid? SigningResetRequestId { get; set; }
    public DateTimeOffset? SigningResetRequestedAt { get; set; }
    public Guid? SigningResetRequestedByUserId { get; set; }
    public string? SigningResetReason { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Revision { get; set; }
}

/// <summary>
/// A per-panel service package bundled into a 30/70 contract: the issue-time quotation snapshot (immutable), its share of each installment
/// (financial allocation only — the customer pays the installment amounts, never a separate package amount) and its provisioning state. It is a
/// contractual commitment, not a subscription: a subscription is provisioned only after the contract is fully paid, the installation handed over
/// and the panels reconciled with the real installed assets.
/// </summary>
public sealed class ContractServicePackage
{
    public Guid Id { get; set; }
    public Guid ContractId { get; set; }
    public Guid QuotationId { get; set; }
    public Guid QuotationServicePackageId { get; set; }
    public string Kind { get; set; } = null!;
    public Guid PackageId { get; set; }
    public string PackageName { get; set; } = null!;
    public string? Description { get; set; }
    public string? ImageUrl { get; set; }
    public string PricingUnit { get; set; } = null!;
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public decimal TotalAmount { get; set; }
    public int DurationMonths { get; set; }
    public string? VisitMonths { get; set; }
    public string? CoveredDisasterTypes { get; set; }
    public decimal? CoveragePercent { get; set; }
    public decimal? PerIncidentLimit { get; set; }
    public decimal? TermLimit { get; set; }
    public int CatalogRevision { get; set; }
    public DateTimeOffset SnapshotAt { get; set; }

    /// <summary>Share of installment 1 (Round(total × 30 %, away from zero)) and of installment 2 (the rest): Σ = <see cref="TotalAmount"/>.</summary>
    public decimal DepositAllocation { get; set; }
    public decimal BalanceAllocation { get; set; }

    public string Status { get; set; } = ContractServicePackageStatuses.Committed;
    /// <summary>The subscription provisioned for it (PROVISIONED only).</summary>
    public Guid? SubscriptionId { get; set; }
    /// <summary>Why it waits for review (RECONCILIATION_REQUIRED), or why it was discarded.</summary>
    public string? StatusReason { get; set; }
    public DateTimeOffset? StatusChangedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Revision { get; set; }
}

public static class ContractServicePackageStatuses
{
    /// <summary>Part of the contract; not yet fully funded / handed over / reconciled. Grants nothing.</summary>
    public const string Committed = "COMMITTED";
    /// <summary>The contract was discarded before the deposit (customer withdrew): nothing was paid, nothing is owed.</summary>
    public const string Discarded = "DISCARDED";
    /// <summary>The contract is fully paid but the installed panels do not match the contracted quantity: staff review; no coverage, no money change.</summary>
    public const string ReconciliationRequired = "RECONCILIATION_REQUIRED";
    /// <summary>The subscription and its panel allocations exist (its own status says whether the term started / is active).</summary>
    public const string Provisioned = "PROVISIONED";
    public static readonly IReadOnlyList<string> All = [Committed, Discarded, ReconciliationRequired, Provisioned];
}

/// <summary>Every signed scan the customer submitted and how it was reviewed (rejected scans are kept).</summary>
public sealed class ContractSignatureSubmission
{
    public Guid Id { get; set; }
    public Guid ContractId { get; set; }
    public Guid FileId { get; set; }
    public string FileSha256 { get; set; } = null!;
    public string OfficialDocumentSha256 { get; set; } = null!;
    public Guid SubmittedByUserId { get; set; }
    public DateTimeOffset SubmittedAt { get; set; }
    public string Outcome { get; set; } = null!;
    public Guid? ReviewedByUserId { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? RejectionReason { get; set; }
}

public sealed class ContractEvent
{
    public Guid Id { get; set; }
    public Guid ContractId { get; set; }
    public string EventType { get; set; } = null!;
    public string? FromStatus { get; set; }
    public string? ToStatus { get; set; }
    public Guid ActorUserId { get; set; }
    public string? Detail { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public static class ContractStatuses
{
    public const string Draft = "DRAFT";
    public const string Issued = "ISSUED";
    public const string AwaitingSignature = "AWAITING_SIGNATURE";
    public const string UnderReview = "UNDER_REVIEW";
    public const string SignatureRejected = "SIGNATURE_REJECTED";
    public const string Signed = "SIGNED";
    public const string Paid = "PAID";
    public const string Superseded = "SUPERSEDED";
    /// <summary>An initial draft the Sales owner explicitly discarded before it was issued. Terminal: never issued, signed, paid or reactivated.</summary>
    public const string Discarded = "DISCARDED";

    public static readonly IReadOnlyList<string> All = [Draft, Issued, AwaitingSignature, UnderReview, SignatureRejected, Signed, Paid, Superseded, Discarded];

    /// <summary>A contract that still binds or may still bind the request (anything but superseded or discarded).</summary>
    public static bool IsLive(string status) => status is not (Superseded or Discarded);

    /// <summary>States the customer can see (legacy contracts).</summary>
    public static readonly IReadOnlyList<string> CustomerVisible = [AwaitingSignature, UnderReview, SignatureRejected, Signed, Paid, Superseded];

    /// <summary>
    /// Whether the customer sees this contract: legacy contracts from AWAITING_SIGNATURE on; payment-plan contracts from their creation at the on-site
    /// agreement (DRAFT = preview before the deposit), except a DISCARDED one.
    /// </summary>
    public static bool IsCustomerVisible(CustomerContract c)
        => c.PaymentPlan is null ? CustomerVisible.Contains(c.Status) : c.Status != Discarded;

    /// <summary>
    /// Ready for installation: a legacy contract when fully PAID; a payment-plan contract when fully PAID, or SIGNED with its deposit paid. Business V4: both
    /// parties sign before the deposit, so a SIGNED contract waits for the deposit (<paramref name="depositPaidAt"/>); a contract without the review lifecycle
    /// (<paramref name="technicalReviewStatus"/> null) was always signed after its deposit. 100% payment is not required for payment-plan contracts.
    /// </summary>
    public static bool IsReadyForInstallation(string status, string? paymentPlan, string? technicalReviewStatus, DateTimeOffset? depositPaidAt)
        => paymentPlan is null ? status == Paid
            : status == Paid || (status == Signed && (depositPaidAt is not null || technicalReviewStatus is null));

    public static bool IsReadyForInstallation(CustomerContract c) => IsReadyForInstallation(c.Status, c.PaymentPlan, c.TechnicalReviewStatus, c.DepositPaidAt);

    /// <summary>
    /// Rolling-deploy safety (Business V4): a deposit settled by an older API instance has no <see cref="CustomerContract.DepositPaidAt"/>; it is taken from the
    /// PAID deposit installment when the contract becomes SIGNED.
    /// </summary>
    public static void RecordDepositPaid(CustomerContract c, IEnumerable<ContractInstallment> installments)
    {
        if (c.DepositPaidAt is null && installments.FirstOrDefault(i => i.Kind == InstallmentKinds.Deposit && i.Status == InstallmentStatuses.Paid) is { } deposit)
            c.DepositPaidAt = deposit.PaidAt ?? deposit.UpdatedAt;
    }
}

/// <summary>
/// Contract preparation and review lifecycle (Business V3; reinterpreted by Business V4, 2026-12-12 — same stored values, no separate Manager approval):
/// DRAFT = the technician prepares it; PENDING_REVIEW = finalized by the technician, open for the customer's signature and then the Manager's review and
/// countersignature; APPROVED = countersigned by the Manager (both signatures; for contracts approved under V3 before the deposit, the V3 approval);
/// RETURNED = rejected by the Manager with a reason (signatures invalidated), back to the technician.
/// </summary>
public static class ContractTechnicalReviewStatuses
{
    /// <summary>Prepared from the agreed quotation; the technician reviews, supplements and finalizes it.</summary>
    public const string Draft = "DRAFT";
    /// <summary>Finalized: waiting for the customer's signature, then the Manager's countersignature.</summary>
    public const string PendingReview = "PENDING_REVIEW";
    /// <summary>Countersigned by the Manager (Business V4) — the contract is SIGNED by both parties.</summary>
    public const string Approved = "APPROVED";
    /// <summary>Rejected by the Manager with a reason; the technician corrects and finalizes again; both parties sign again.</summary>
    public const string Returned = "RETURNED";
    public static readonly IReadOnlyList<string> All = [Draft, PendingReview, Approved, Returned];

    /// <summary>True when the contract may progress to the deposit / signature (legacy contracts have no review).</summary>
    public static bool AllowsProgress(string? status) => status is null or Approved;
}

public static class SignatureOutcomes
{
    public const string Pending = "PENDING";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
}

public static class ContractErrorCodes
{
    public const string NotFound = "CONTRACT_NOT_FOUND";
    /// <summary>
    /// The installation contract's quotation has no catalog physical equipment line (panel, inverter, battery, meter): it cannot be finalized for signing,
    /// because the signed equipment is what the installation must register and the warranty schedule covers (409).
    /// </summary>
    public const string EquipmentRequired = "CONTRACT_EQUIPMENT_REQUIRED";
    public const string QuotationNotAccepted = "CONTRACT_QUOTATION_NOT_ACCEPTED";
    /// <summary>The on-site survey was amended after the quotation was made: the quotation no longer describes the surveyed installation (409).</summary>
    public const string SurveyChanged = "CONTRACT_SURVEY_CHANGED";
    /// <summary>The survey request was withdrawn or closed: no contract can be made for it (409).</summary>
    public const string RequestClosed = "CONTRACT_REQUEST_CLOSED";
    /// <summary>Only an initial DRAFT can be discarded (not an amendment draft, not an issued or later contract) (409).</summary>
    public const string NotDiscardable = "CONTRACT_NOT_DISCARDABLE";
    /// <summary>The quotation's contract draft was discarded; a new contract for the same quotation is not a defined process (409).</summary>
    public const string DraftDiscarded = "CONTRACT_DRAFT_DISCARDED";
    /// <summary>A non-empty discard reason (≤ 1000) is required (400).</summary>
    public const string DiscardReasonRequired = "CONTRACT_DISCARD_REASON_REQUIRED";
    /// <summary>A contract cannot be issued without its contractual terms (400). Contracts issued earlier keep their state.</summary>
    public const string TermsRequired = "CONTRACT_TERMS_REQUIRED";
    public const string AlreadyExists = "CONTRACT_ALREADY_EXISTS";
    public const string InvalidState = "CONTRACT_INVALID_STATE";
    public const string StaleRevision = "CONTRACT_STALE_REVISION";
    public const string CanonicalHashMismatch = "CONTRACT_CANONICAL_HASH_MISMATCH";
    public const string DocumentMissing = "CONTRACT_DOCUMENT_MISSING";
    /// <summary>No signed-scan submission with that id on this contract version (404).</summary>
    public const string SubmissionNotFound = "CONTRACT_SUBMISSION_NOT_FOUND";
    public const string WrongDocumentVersion = "CONTRACT_WRONG_DOCUMENT_VERSION";
    public const string ReasonRequired = "CONTRACT_REJECTION_REASON_REQUIRED";
    public const string InvalidWarranty = "CONTRACT_WARRANTY_VALIDATION_FAILED";
    public const string WarrantyRequired = "CONTRACT_WARRANTY_REQUIRED";
    /// <summary>
    /// Paper pages of a deposit-first contract still in flight whose review is not APPROVED (409). Business V4: such contracts are signed in the app instead.
    /// </summary>
    public const string TechnicalApprovalRequired = "CONTRACT_TECHNICAL_APPROVAL_REQUIRED";
    /// <summary>The contract's warranty schedule has lines without a policy: an Admin must configure and a Manager activate them first (409).</summary>
    public const string WarrantyPolicyMissing = "CONTRACT_WARRANTY_POLICY_MISSING";
    /// <summary>The technical survey is not completed or concluded NOT_FEASIBLE (409).</summary>
    public const string SurveyNotFeasible = "CONTRACT_SURVEY_NOT_FEASIBLE";
    /// <summary>The customer's personal identification number (12-digit CCCD) or the account's full name is missing / invalid for finalization (400).</summary>
    public const string CustomerIdentityInvalid = "CONTRACT_CUSTOMER_IDENTITY_VALIDATION_FAILED";
    /// <summary>A payment of the deposit is open: cancel it before changing the approved contract (409).</summary>
    public const string PaymentOpen = "CONTRACT_PAYMENT_OPEN";
    /// <summary>A contract is created only from an installation quotation whose payment was verified (409).</summary>
    public const string PaymentRequired = "CONTRACT_PAYMENT_REQUIRED";
}

/// <summary>
/// An in-app handwritten signature of a Business V3 contract (2026-12-11): an image of the signer's handwriting captured in their authenticated account, bound to the
/// Manager-approved contract revision and the SHA-256 of the signing document. Evidence of consent — NOT a certified digital signature (no PKI / CA).
/// One per party (CUSTOMER, COMPANY); immutable once recorded. The contract becomes SIGNED when both parties signed.
/// </summary>
public sealed class ContractInAppSignature
{
    public Guid Id { get; set; }
    public Guid ContractId { get; set; }
    /// <summary><see cref="SigningParties"/>.</summary>
    public string Party { get; set; } = null!;
    public Guid SignerUserId { get; set; }
    /// <summary>The signer's account role when signing (CUSTOMER, MANAGER or ADMIN).</summary>
    public string SignerRole { get; set; } = null!;
    /// <summary>COMPANY: the signatory authorization the representative signed under.</summary>
    public Guid? SignatoryId { get; set; }
    public string Method { get; set; } = SigningMethods.InAppHandwritten;
    /// <summary>The verified CONTRACT_SIGNATURE image uploaded by the signer, and its SHA-256 at verification.</summary>
    public Guid SignatureFileId { get; set; }
    public string SignatureFileSha256 { get; set; } = null!;
    /// <summary>SHA-256 (hex) of the signing document (contract content + warranty schedule + approved revision) the signer saw and accepted.</summary>
    public string DocumentHash { get; set; } = null!;
    /// <summary>The Manager-approved contract revision the signature is bound to.</summary>
    public int ApprovedRevision { get; set; }
    /// <summary>The signer explicitly accepted the contractual terms (always true; the request is refused otherwise).</summary>
    public bool TermsAccepted { get; set; }
    public string AcceptanceStatementVersion { get; set; } = null!;
    /// <summary>Server time of the signature.</summary>
    public DateTimeOffset SignedAt { get; set; }

    /// <summary>The signing session the signature belongs to (part of its document hash).</summary>
    public int SigningSession { get; set; } = 1;
    /// <summary><see cref="InAppSignatureStatuses"/>: VALID, or WITHDRAWN (kept as evidence; never deleted, never reusable).</summary>
    public string Status { get; set; } = InAppSignatureStatuses.Valid;
    public DateTimeOffset? WithdrawnAt { get; set; }
    public Guid? WithdrawnByUserId { get; set; }
    public string? WithdrawalReason { get; set; }
}

public static class InAppSignatureStatuses
{
    public const string Valid = "VALID";
    public const string Withdrawn = "WITHDRAWN";
    public static readonly IReadOnlyList<string> All = [Valid, Withdrawn];
}

/// <summary>
/// The finalized signed contract document of an in-app signed contract (Business V3): the frozen approved package (content, survey facts, configuration, payment
/// terms, warranty schedule, signer identities and signature references) captured when the second party signed, and the server-rendered PDF. Generation is
/// idempotent (one GENERATED document per contract) and retryable; a failure never touches the signatures and never reports a PDF that does not exist.
/// </summary>
public sealed class ContractFinalDocument
{
    public Guid Id { get; set; }
    public Guid ContractId { get; set; }
    public string Status { get; set; } = ContractFinalDocumentStatuses.Pending;
    /// <summary>The frozen document data (JSON) the PDF is rendered from — never the mutable catalog or current records.</summary>
    public string PackageJson { get; set; } = null!;
    /// <summary>SHA-256 of <see cref="PackageJson"/> (the frozen content), distinct from <see cref="PdfSha256"/> (the generated file).</summary>
    public string PackageSha256 { get; set; } = null!;
    /// <summary>The signing-document hash both signatures are bound to, and its approved revision / session.</summary>
    public string DocumentHash { get; set; } = null!;
    public int ApprovedRevision { get; set; }
    public int SigningSession { get; set; }
    public Guid RequestedByUserId { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? LastAttemptAt { get; set; }
    public string? LastError { get; set; }
    public Guid? FileId { get; set; }
    public string? PdfSha256 { get; set; }
    public long? PdfSizeBytes { get; set; }
    public string? RendererVersion { get; set; }
    public DateTimeOffset? GeneratedAt { get; set; }
    /// <summary>The worker currently generating (GENERATING): its token and lease end (an expired lease may be reclaimed).</summary>
    public Guid? LeaseToken { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Revision { get; set; }
}

public static class ContractFinalDocumentStatuses
{
    public const string Pending = "PENDING";
    /// <summary>Claimed by one worker (lease) while rendering / storing.</summary>
    public const string Generating = "GENERATING";
    public const string Generated = "GENERATED";
    public const string Failed = "FAILED";
    public static readonly IReadOnlyList<string> All = [Pending, Generating, Generated, Failed];
}

public static class SigningParties
{
    public const string Customer = "CUSTOMER";
    public const string Company = "COMPANY";
    public static readonly IReadOnlyList<string> All = [Customer, Company];
}

public static class SigningMethods
{
    /// <summary>Photographed pages of the paper contract (existing flow).</summary>
    public const string Paper = "PAPER";
    /// <summary>Handwritten signature drawn in the authenticated app (image evidence, not a certified digital signature).</summary>
    public const string InAppHandwritten = "IN_APP_HANDWRITTEN";
}

/// <summary>
/// An explicit authorization (granted by an Admin) for a Manager account to countersign contracts on behalf of SmartSolar (Business V4: Managers only;
/// authorizations held by Admin accounts no longer allow signing). The countersignature is the Manager's review of the contract.
/// </summary>
public sealed class ContractSignatory
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    /// <summary>Position / mandate shown on the contract (e.g. "Giám đốc", "Phó giám đốc theo ủy quyền số …").</summary>
    public string Title { get; set; } = null!;
    public string? MandateReference { get; set; }
    public Guid AuthorizedByUserId { get; set; }
    public DateTimeOffset AuthorizedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? RevokedByUserId { get; set; }
    public string? RevokeReason { get; set; }
}

public static class ContractSigningErrorCodes
{
    /// <summary>The contract is not ready for in-app signing (not V3, not approved, deposit not verified, wrong state) (409).</summary>
    public const string NotReady = "CONTRACT_SIGNING_NOT_READY";
    /// <summary>The document hash / approved revision sent is not the current approved signing document (409).</summary>
    public const string DocumentChanged = "CONTRACT_SIGNING_DOCUMENT_CHANGED";
    /// <summary>The party already signed (409).</summary>
    public const string AlreadySigned = "CONTRACT_SIGNING_ALREADY_SIGNED";
    /// <summary>The terms were not explicitly accepted, or the statement version is not the current one (400).</summary>
    public const string TermsNotAccepted = "CONTRACT_SIGNING_TERMS_VALIDATION_FAILED";
    /// <summary>The company representative has no active signatory authorization (403-like, mapped 409 to avoid role disclosure).</summary>
    public const string SignatoryNotAuthorized = "CONTRACT_SIGNATORY_NOT_AUTHORIZED";
    /// <summary>The customer has not signed yet: the company counter-signs after the customer (409).</summary>
    public const string CustomerSignatureRequired = "CONTRACT_SIGNING_CUSTOMER_FIRST";
    /// <summary>The other signing method is in progress or done (paper pages vs in-app) (409).</summary>
    public const string MethodConflict = "CONTRACT_SIGNING_METHOD_CONFLICT";
    public const string SignatoryNotFound = "CONTRACT_SIGNATORY_NOT_FOUND";
    public const string SignatureNotFound = "CONTRACT_SIGNATURE_NOT_FOUND";
    /// <summary>No withdrawable one-sided in-app signature, or no pending reset request (409).</summary>
    public const string NothingToReset = "CONTRACT_SIGNING_NOTHING_TO_RESET";
    public const string FinalDocumentNotFound = "CONTRACT_FINAL_DOCUMENT_NOT_FOUND";
    /// <summary>The signing session / reset request answered is not the current one (409).</summary>
    public const string SessionMismatch = "CONTRACT_SIGNING_SESSION_MISMATCH";
    /// <summary>The finalized PDF is not generated yet (PENDING / FAILED) (409).</summary>
    public const string FinalDocumentNotReady = "CONTRACT_FINAL_DOCUMENT_NOT_READY";
}
