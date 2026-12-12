using SmartSolar.Modules.Common.Persistence;

namespace SmartSolar.Modules.Payments;

public sealed record PaymentLinkRequest(long OrderCode, long Amount, string Description, string ReturnUrl, string CancelUrl, DateTimeOffset ExpiresAt, string? BuyerName, string? BuyerEmail, string? BuyerPhone);

public enum GatewayCallStatus { Succeeded = 1, NotConfigured = 2, Rejected = 3, Unavailable = 4 }

public sealed record PaymentLinkResult(GatewayCallStatus Status, string? PaymentLinkId, string? CheckoutUrl, string? QrCode, string? Error);

/// <summary>Server-to-server view of a payment link (trusted: authenticated provider API over TLS).</summary>
public sealed record ProviderPaymentStatus(GatewayCallStatus CallStatus, string? Status, long? Amount, long? AmountPaid, string? Reference, DateTimeOffset? TransactionAt, string? Error);

/// <summary>Verified webhook content. <see cref="SignatureValid"/> false means nothing else may be trusted.</summary>
public sealed record WebhookNotification(bool SignatureValid, bool Success, string? Code, long? OrderCode, long? Amount, string? Reference,
    string? Currency, DateTimeOffset? TransactionAt, string? PaymentLinkId, string? Error);

/// <summary>Payment provider port. PayOS today; the domain never depends on PayOS types.</summary>
public interface IPaymentGateway
{
    string ProviderName { get; }
    Task<PaymentLinkResult> CreatePaymentLinkAsync(PaymentLinkRequest request, CancellationToken cancellationToken);
    Task<ProviderPaymentStatus> GetPaymentStatusAsync(long orderCode, CancellationToken cancellationToken);
    Task<GatewayCallStatus> CancelPaymentLinkAsync(long orderCode, string reason, CancellationToken cancellationToken);

    /// <summary>Parses and verifies a raw webhook body (signature over the data object). Never throws for bad input.</summary>
    WebhookNotification VerifyWebhook(string rawBody);
}

/// <param name="PaymentPlan">Non-null for a 30/70 contract: it is paid per installment (CONTRACT_INSTALLMENT lines), never with a 100% contract payment.</param>
public sealed record PayableContract(Guid ContractId, string ContractNumber, Guid CustomerUserId, string Status, decimal TotalAmount, string Currency,
    string CustomerName, string? CustomerEmail, string? CustomerPhone, string? PaymentPlan = null);

/// <summary>
/// Applies the after-sales items of a verified checkout (packages, repair quotations). Implemented by the AfterSales module and
/// called by <see cref="PaymentService"/> INSIDE the confirmation transaction, so the attempt and every item are settled together
/// exactly once. The implementation sets each item's Status (SETTLED or REVIEW_REQUIRED with a Note) and may add its own rows.
/// </summary>
public interface IPaymentItemSettlement
{
    Task SettleAsync(PaymentAttempt attempt, IReadOnlyList<PaymentAttemptItem> items, DateTimeOffset providerPaidAt, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Money was received for <paramref name="attempt"/> but nothing could be settled with it (duplicate payment of a paid contract,
    /// wrong amount, contract no longer payable): record it as an <see cref="UnappliedPayment"/> in the same confirmation transaction (a record, not a refund).
    /// </summary>
    Task RecordUnappliedPaymentAsync(PaymentAttempt attempt, decimal amount, string reason, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Before a Manager/Admin records cash for <paramref name="items"/>: null when every line can still be applied now (the package / quotation waits for
    /// exactly this attempt, the quotation has not expired); otherwise the reason, and no money is recorded. Called inside the confirmation transaction.
    /// </summary>
    Task<string?> CashSettlementProblemAsync(PaymentAttempt attempt, IReadOnlyList<PaymentAttemptItem> items, DateTimeOffset now, CancellationToken cancellationToken)
        => Task.FromResult<string?>(null);
}

/// <summary>One after-sales line of a checkout (the contract line is added by the payment service itself).</summary>
public sealed record CheckoutItem(string ItemType, Guid? SubscriptionId, Guid? QuotationId, decimal Amount, Guid? InstallationQuotationId = null,
    Guid? ContractInstallmentId = null);

/// <param name="Method">ONLINE or CASH.</param>
public sealed record PaymentAttemptFilter(string? Method = null, string? Status = null, DateTimeOffset? CreatedFrom = null, DateTimeOffset? CreatedTo = null,
    Guid? CustomerUserId = null);

public interface IPaymentUnitOfWork : ITransactionalUnitOfWork
{
    Task<PayableContract?> GetContractAsync(Guid contractId, CancellationToken cancellationToken);
    Task<PaymentAttempt?> FindAttemptAsync(Guid attemptId, bool track, CancellationToken cancellationToken);
    Task<PaymentAttempt?> FindByOrderCodeAsync(long orderCode, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<PaymentAttempt>> ListAttemptsAsync(Guid contractId, CancellationToken cancellationToken);

    /// <summary>Every attempt that carries a line for the installation quotation (any status).</summary>
    Task<IReadOnlyList<PaymentAttempt>> ListAttemptsForInstallationQuotationAsync(Guid quotationId, CancellationToken cancellationToken);

    /// <summary>Every attempt with a line paying the installment (any status).</summary>
    Task<IReadOnlyList<PaymentAttempt>> ListAttemptsForInstallmentAsync(Guid installmentId, CancellationToken cancellationToken);
    Task<int> CountAttemptsSinceAsync(Guid contractId, DateTimeOffset since, CancellationToken cancellationToken);
    Task<IReadOnlyList<Guid>> ListAttemptsToReconcileAsync(DateTimeOffset checkedBefore, int limit, CancellationToken cancellationToken);
    Task<IReadOnlyList<PaymentEvent>> GetEventsAsync(Guid contractId, CancellationToken cancellationToken);
    Task<bool> WebhookSeenAsync(string payloadSha256, CancellationToken cancellationToken);

    /// <summary>Contract SIGNED → PAID (conditional); false when it was not SIGNED. The event's actor is <paramref name="actorUserId"/> (cash
    /// confirmation) or the customer (verified online payment).</summary>
    Task<bool> TryMarkContractPaidAsync(Guid contractId, DateTimeOffset now, CancellationToken cancellationToken, Guid? actorUserId = null, string? detail = null);
    Task<bool> IsContractPaidAsync(Guid contractId, CancellationToken cancellationToken);
    /// <summary>The contracts of these 30/70 installments (for the post-commit installation follow-up of a settled deposit / balance).</summary>
    Task<IReadOnlyList<Guid>> GetInstallmentContractIdsAsync(IReadOnlyCollection<Guid> installmentIds, CancellationToken cancellationToken);

    Task<IReadOnlyList<PaymentAttemptItem>> GetItemsAsync(Guid attemptId, bool track, CancellationToken cancellationToken);
    void AddItem(PaymentAttemptItem item);

    /// <summary>One page of attempts filtered in SQL (each filter null = any; dates on created_at, [from, to)), newest first (id tie-breaker), with the total.</summary>
    Task<(IReadOnlyList<PaymentAttempt> Rows, int Total)> PageAttemptsAsync(PaymentAttemptFilter filter, int skip, int take, CancellationToken cancellationToken);

    /// <summary>The lines of several attempts at once (no per-row query).</summary>
    Task<IReadOnlyList<PaymentAttemptItem>> GetItemsForAttemptsAsync(IReadOnlyCollection<Guid> attemptIds, CancellationToken cancellationToken);

    void AddAttempt(PaymentAttempt attempt);
    void AddEvent(PaymentEvent paymentEvent);
    void AddWebhookEvent(PaymentWebhookEvent webhookEvent);

    // ---- Technician cash receipts (2026-11-27) ----
    void AddCashReceipt(CashReceiptSubmission receipt);
    Task<CashReceiptSubmission?> FindCashReceiptAsync(Guid receiptId, bool track, CancellationToken cancellationToken);
    /// <summary>Every submission of these attempts (any status).</summary>
    Task<IReadOnlyList<CashReceiptSubmission>> ListCashReceiptsAsync(IReadOnlyCollection<Guid> attemptIds, CancellationToken cancellationToken);
    Task<bool> HasOpenCashReceiptAsync(Guid attemptId, CancellationToken cancellationToken);
    /// <summary>True when another attempt already uses the receipt number (a CASH confirmation, or a SUBMITTED / ACCEPTED receipt).</summary>
    Task<bool> IsCashReceiptNumberUsedAsync(string receiptNumber, Guid exceptAttemptId, CancellationToken cancellationToken);
    /// <summary>True when the file is already the evidence of another attempt (its confirmation or one of its non-rejected receipts).</summary>
    Task<bool> IsCashEvidenceUsedAsync(Guid fileId, Guid exceptAttemptId, CancellationToken cancellationToken);
    /// <summary>One page of receipts with their review context (status null = any), newest first, with the total.</summary>
    Task<(IReadOnlyList<CashReceiptRow> Rows, int Total)> PageCashReceiptsAsync(string? status, int skip, int take, CancellationToken cancellationToken, string? kind = null);
    Task<CashReceiptRow?> GetCashReceiptRowAsync(Guid receiptId, CancellationToken cancellationToken);
    /// <summary>Every receipt sent for an after-sales quotation (any attempt, any status), oldest first.</summary>
    Task<IReadOnlyList<CashReceiptSubmission>> ListCashReceiptsForQuotationAsync(Guid quotationId, CancellationToken cancellationToken);
    /// <summary>
    /// True when the technician reported the cash of this attempt as taken and it is not settled: a receipt is under review, or the latest one was
    /// rejected for a collection made by <paramref name="deadline"/> (a corrected receipt is expected; the customer is not asked to pay again).
    /// </summary>
    Task<bool> IsCashReportedCollectedAsync(Guid attemptId, DateTimeOffset deadline, CancellationToken cancellationToken);
}
