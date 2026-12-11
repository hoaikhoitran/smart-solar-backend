using System.Text.Json;
using SmartSolar.Modules.Common.Paging;
using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Scheduling.Domain;

namespace SmartSolar.Modules.AfterSales;

public sealed record RefundView(Guid RefundId, string Status, Guid? ServiceItemId, Guid? QuotationId, Guid? RequestId, Guid? PaymentAttemptId, decimal PaidAmount,
    decimal? RefundAmount, string Reason, DateTimeOffset CreatedAt, DateTimeOffset? RefundedAt, string? RefundReference, Guid? EvidenceFileId, int Revision);

public sealed record SettleRefundInput(string? RefundReference, DateTimeOffset? RefundedAt, Guid? EvidenceFileId, string? Note, int ExpectedRevision);

/// <summary>The refund rule applied to one failed paid item (server-computed from the agreed quotation line).</summary>
public sealed record FailedRepairRefund(decimal? RefundableAmount, decimal RetainedAmount, string Basis);

/// <summary>
/// Financial resolution of a failed paid off-site repair (Business V3). The refund is attributable to the unsuccessful work of the item's agreed quotation line:
/// its PARTS and LABOR amounts are refunded; TRANSPORT (the pickup was performed: a completed service) is retained. No fee is ever added. The refund never
/// exceeds what the customer paid for that quotation minus the refunds already recorded for it, and is recorded once per item (unique index). When the paid
/// amount was disaster-supported the attributable customer share is not identifiable: REQUIRES_FINANCIAL_REVIEW, decided by Sales / Admin within the paid
/// amount. A refund is REFUNDED only when Sales / Admin records the actual settlement (reference + verified evidence); nothing claims PayOS / cash returned.
/// </summary>
public sealed class FailedRepairRefunds(IAfterSalesUnitOfWork data, FileService files, WorkingCalendar calendar, TimeProvider time)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Pure rule over the paid quotation line of the failed item.</summary>
    /// <param name="paidAmount">The verified payment of the quotation (customer amount, bounded by the paid attempt).</param>
    /// <param name="alreadyRefunded">Every non-rejected refund already recorded against the same verified payment / quotation.</param>
    /// <param name="transportPerformed">The device was actually picked up (acknowledged custody): only then is quoted TRANSPORT a completed service.</param>
    public static FailedRepairRefund Compute(ServiceQuotation quotation, Guid itemId, decimal paidAmount, decimal alreadyRefunded, bool transportPerformed)
    {
        if (quotation.DisasterSupportAmount > 0)
            return new FailedRepairRefund(null, 0, "disaster-supported payment: the customer's share of the unsuccessful work is not identifiable");
        decimal parts = 0, labor = 0, transport = 0;
        var found = false;
        using (var document = JsonDocument.Parse(quotation.LinesJson))
            foreach (var line in document.RootElement.EnumerateArray())
            {
                if (!line.TryGetProperty("itemId", out var id) || id.ValueKind != JsonValueKind.String || id.GetGuid() != itemId) continue;
                found = true;
                parts = Amount(line, "partsAmount");
                labor = Amount(line, "laborAmount");
                transport = Amount(line, "transportAmount");
            }
        if (!found) return new FailedRepairRefund(null, 0, "the failed item has no line in the paid quotation");
        var cap = Math.Max(0, paidAmount - alreadyRefunded);
        // TRANSPORT is retained only when it was explicitly quoted AND performed; otherwise it is refunded with the unsuccessful work. No fee is added.
        var retained = transport > 0 && transportPerformed ? transport : 0;
        var refundable = Math.Min(parts + labor + (transport - retained), cap);
        return new FailedRepairRefund(refundable, retained,
            $"refund parts {parts:0} + labor {labor:0}{(transport > retained ? $" + unperformed transport {transport - retained:0}" : "")} (capped at {cap:0} still refundable of {paidAmount:0} paid); "
            + $"retained {(retained > 0 ? $"performed transport {retained:0}" : "nothing")}");
    }

    /// <summary>Applies the rule when a Manager records NOT_REPAIRED for a PAID item (inside that transaction). Idempotent per item.</summary>
    public static async Task ApplyAsync(IAfterSalesUnitOfWork data, ServiceRequest request, ServiceItem failedItem, EquipmentPickupItem pickupItem, Guid managerUserId,
        DateTimeOffset now, CancellationToken token, bool transportPerformed = true)
    {
        if (failedItem.QuotationId is not { } quotationId || await data.FindQuotationAsync(quotationId, false, token) is not { Status: QuotationStatuses.Paid } quotation) return;
        // Same lock as every other refund decision of this installation: cumulative limits are computed and written one at a time.
        if (await data.GetInstallationAsync(request.ProjectId, token) is { } installation) await data.LockContractAsync(installation.ContractId, token);
        if (await data.FindRefundForItemAsync(failedItem.Id, false, token) is not null) return;
        var (paid, refunded) = await PaidAndRefundedAsync(data, quotation, token);
        var rule = paid is { } verified ? Compute(quotation, failedItem.Id, verified, refunded, transportPerformed)
            : new FailedRepairRefund(null, 0, "no verified payment attempt is linked to the paid quotation");
        if (rule.RefundableAmount is not { } amount)
        {
            pickupItem.FinancialResolutionStatus = FinancialResolutionStatuses.RequiresFinancialReview;
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "FINANCIAL_REVIEW_REQUIRED", managerUserId, $"item {failedItem.Id}: {rule.Basis}", now);
            AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Sales, token), "FAILED_REPAIR_FINANCIAL_REVIEW",
                $"{request.RequestNumber}: a paid repair failed; decide the refund within the paid amount.", now, request.Id);
            return;
        }
        if (amount <= 0)
        {
            pickupItem.FinancialResolutionStatus = FinancialResolutionStatuses.NoRefundDue;
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "NO_REFUND_DUE", managerUserId, $"item {failedItem.Id}: {rule.Basis}", now);
            return;
        }
        data.Add(NewRefund(request, quotation, failedItem.Id, amount, $"Failed paid repair: {rule.Basis}", managerUserId, now));
        pickupItem.FinancialResolutionStatus = FinancialResolutionStatuses.RefundPending;
        AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "FAILED_REPAIR_REFUND_DUE", managerUserId, $"item {failedItem.Id}: {amount:0} VND; {rule.Basis}", now);
        AfterSalesHistory.Notify(data, request.CustomerUserId, "FAILED_REPAIR_REFUND_DUE",
            $"{request.RequestNumber}: sửa chữa không thành công; SmartSolar sẽ hoàn {amount:N0} VND cho phần việc không thực hiện được.", now, request.Id);
        AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Sales, token), "FAILED_REPAIR_REFUND_DUE",
            $"{request.RequestNumber}: refund {amount:N0} VND to settle and record.", now, request.Id);
    }

    // ================================================================== Sales / Admin

    public async Task<PagedResult<RefundView>> PageAsync(string? status, PageRequest page, CancellationToken cancellationToken)
    {
        var (rows, total) = await data.PageRefundRecordsAsync(status?.Trim().ToUpperInvariant(), page.Skip, page.PageSize, cancellationToken);
        return page.Result(rows.Select(View).ToList(), total);
    }

    /// <summary>Records the actual settlement of a computed refund (reference + verified PAYMENT_EVIDENCE uploaded by the actor). Once per refund.</summary>
    public async Task<OperationResult<RefundView>> SettleAsync(Guid actorUserId, Guid refundId, SettleRefundInput input, CancellationToken cancellationToken)
    {
        if (await RoleProblemAsync(actorUserId, cancellationToken) is { } forbidden) return forbidden.As<RefundView>();
        var reference = Text.Trim(input.RefundReference, 100);
        if (reference is null || input.EvidenceFileId is not { } evidenceId || input.RefundedAt is null)
            return OperationResult<RefundView>.Fail(AfterSalesErrorCodes.ValidationFailed, "The settlement reference, its date and the verified evidence are required.");
        var verified = await files.RequireVerifiedAsync([evidenceId], FilePurposes.PaymentEvidence, actorUserId, cancellationToken);
        if (!verified.Succeeded) return verified.As<RefundView>();
        RefundRecord? refund = null;
        var result = await RunAsync(async token =>
        {
            refund = await data.FindRefundRecordAsync(refundId, true, token);
            if (refund is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.RefundNotFound, "Refund was not found.");
            if (refund.Revision != input.ExpectedRevision)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.StaleRevision, "The refund changed meanwhile. Reload and try again.", new { currentRevision = refund.Revision });
            if (refund.Status is not (RefundStatuses.Approved or RefundStatuses.PendingApproval) || refund.ApprovedAmount is not > 0)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, $"The refund is {refund.Status}; only a determined, unsettled refund can be settled.");
            var now = time.GetUtcNow();
            var refundedAt = input.RefundedAt!.Value.ToUniversalTime();
            if (refundedAt > now || refundedAt < refund.CreatedAt)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, "The settlement date must be between the refund's creation and now.");
            refund.Status = RefundStatuses.Refunded;
            refund.ApprovedByUserId ??= actorUserId;
            refund.ApprovedAt ??= now;
            refund.RecordedByUserId = actorUserId;
            refund.RefundedAt = refundedAt;
            refund.RefundReference = reference;
            refund.EvidenceFileId = evidenceId;
            refund.DecisionNote = Text.Trim(input.Note, 1000) ?? refund.DecisionNote;
            refund.UpdatedAt = now;
            refund.Revision++;
            if (refund.ServiceItemId is { } itemId && await data.FindPickupItemForServiceItemAsync(itemId, true, token) is { } pickup)
                pickup.FinancialResolutionStatus = FinancialResolutionStatuses.Refunded;
            if (refund.RequestId is { } requestId)
                AfterSalesHistory.Record(data, EventSubjects.Request, requestId, "REFUND_SETTLED", actorUserId,
                    $"refund {refund.Id}: {refund.ApprovedAmount:0} VND settled ({reference}) on {refundedAt:O}", now);
            AfterSalesHistory.Notify(data, refund.CustomerUserId, "REFUND_SETTLED", $"SmartSolar đã hoàn {refund.ApprovedAmount:N0} VND (tham chiếu {reference}).", now, refund.RequestId);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return result.Succeeded ? OperationResult<RefundView>.Ok(View(refund!)) : result.As<RefundView>();
    }

    /// <summary>
    /// Sales / Admin decide the refund of a failed paid repair whose attributable amount is not identifiable (REQUIRES_FINANCIAL_REVIEW): any amount from 0 to what
    /// the customer still has paid for that quotation, with a reason. Creates the refund to settle, or closes the case with no refund.
    /// </summary>
    public async Task<OperationResult<RefundView?>> ResolveReviewAsync(Guid actorUserId, Guid pickupItemId, decimal? refundAmount, string? reason, CancellationToken cancellationToken)
    {
        if (await RoleProblemAsync(actorUserId, cancellationToken) is { } forbidden) return forbidden.As<RefundView?>();
        var text = Text.Trim(reason, 1000);
        if (text is null || refundAmount is not { } amount || amount < 0 || decimal.Truncate(amount) != amount)
            return OperationResult<RefundView?>.Fail(AfterSalesErrorCodes.ValidationFailed, "A whole-VND refund amount (0 or more) and a reason are required.");
        RefundRecord? created = null;
        var result = await RunAsync(async token =>
        {
            var pickup = await data.FindPickupItemAsync(pickupItemId, true, token);
            if (pickup is null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.PickupItemNotFound, "Pickup item was not found.");
            if (pickup.FinancialResolutionStatus is not (FinancialResolutionStatuses.RequiresFinancialReview or FinancialResolutionStatuses.UnresolvedPaidRepair))
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, "This device has no open financial review.");
            var receipt = (await data.FindPickupReceiptAsync(pickup.ReceiptId, false, token))!;
            var request = (await data.FindRequestAsync(receipt.RequestId, false, token))!;
            var item = (await data.ListItemsAsync(request.Id, false, token)).First(i => i.Id == pickup.ServiceItemId);
            if (item.QuotationId is not { } quotationId || await data.FindQuotationAsync(quotationId, false, token) is not { Status: QuotationStatuses.Paid } quotation)
                return OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, "The item has no paid quotation.");
            if (await data.GetInstallationAsync(request.ProjectId, token) is { } installation) await data.LockContractAsync(installation.ContractId, token);
            if (await data.FindRefundForItemAsync(item.Id, false, token) is not null) return OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, "A refund already exists for this item.");
            var (paid, refunded) = await PaidAndRefundedAsync(data, quotation, token);
            if (paid is not { } verified) return OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, "No verified payment is linked to the paid quotation.");
            var cap = Math.Max(0, verified - refunded);
            if (amount > cap) return OperationResult<bool>.Fail(AfterSalesErrorCodes.ValidationFailed, $"The refund cannot exceed the {cap:0} VND still paid for this quotation.");
            var now = time.GetUtcNow();
            if (amount == 0)
            {
                pickup.FinancialResolutionStatus = FinancialResolutionStatuses.NoRefundDue;
                AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "NO_REFUND_DUE", actorUserId, $"item {item.Id}: financial review: {text}", now);
                return OperationResult<bool>.Ok(true);
            }
            created = NewRefund(request, quotation, item.Id, amount, $"Failed paid repair (financial review): {text}", actorUserId, now);
            data.Add(created);
            pickup.FinancialResolutionStatus = FinancialResolutionStatuses.RefundPending;
            AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "FAILED_REPAIR_REFUND_DUE", actorUserId, $"item {item.Id}: {amount:0} VND decided in review: {text}", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return result.Succeeded ? OperationResult<RefundView?>.Ok(created is null ? null : View(created)) : result.As<RefundView?>();
    }

    // ================================================================== internals

    /// <summary>
    /// The verified paid amount of the quotation (its PAID attempt, bounded by the customer amount) and every non-rejected refund already recorded against that
    /// payment or quotation (failed-repair refunds and financial-review refunds alike). Null paid amount = no verified payment found.
    /// </summary>
    private static async Task<(decimal? Paid, decimal Refunded)> PaidAndRefundedAsync(IAfterSalesUnitOfWork data, ServiceQuotation quotation, CancellationToken token)
    {
        var attempt = quotation.CurrentPaymentAttemptId is { } attemptId ? await data.FindPaymentAttemptAsync(attemptId, token) : null;
        decimal? paid = attempt is { Status: Payments.PaymentStatuses.Paid } ? Math.Min(attempt.Amount, quotation.CustomerAmount) : null;
        var refunded = (await data.ListRefundsForPaymentAsync(quotation.Id, quotation.CurrentPaymentAttemptId, token))
            .Where(r => r.Status != RefundStatuses.Rejected).Sum(r => r.ApprovedAmount ?? 0);
        return (paid, refunded);
    }

    private static RefundRecord NewRefund(ServiceRequest request, ServiceQuotation quotation, Guid itemId, decimal amount, string reason, Guid approverUserId, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(), CustomerUserId = request.CustomerUserId, PaymentAttemptId = quotation.CurrentPaymentAttemptId, QuotationId = quotation.Id, RequestId = request.Id,
            ServiceItemId = itemId, OriginalAmount = quotation.CustomerAmount, ApprovedAmount = amount, Reason = reason.Length <= 1000 ? reason : reason[..1000],
            Status = RefundStatuses.Approved, ApprovedByUserId = approverUserId, ApprovedAt = now, CreatedAt = now, UpdatedAt = now,
        };

    private static decimal Amount(JsonElement line, string name)
        => line.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0;

    private async Task<OperationResult<bool>?> RoleProblemAsync(Guid userId, CancellationToken token)
        => await data.IsActiveUserWithRoleAsync(userId, RoleCodes.Sales, token) || await data.IsActiveUserWithRoleAsync(userId, RoleCodes.Admin, token) ? null
            : OperationResult<bool>.Fail(AfterSalesErrorCodes.RoleNotAuthorized, "Only Sales (or the Admin fallback) records refund settlements.");

    private RefundView View(RefundRecord r) => new(r.Id, r.Status, r.ServiceItemId, r.QuotationId, r.RequestId, r.PaymentAttemptId, r.OriginalAmount, r.ApprovedAmount, r.Reason,
        TimeZoneInfo.ConvertTime(r.CreatedAt, calendar.TimeZone), r.RefundedAt is { } at ? TimeZoneInfo.ConvertTime(at, calendar.TimeZone) : null, r.RefundReference,
        r.EvidenceFileId, r.Revision);

    private async Task<OperationResult<bool>> RunAsync(Func<CancellationToken, Task<OperationResult<bool>>> change, CancellationToken cancellationToken)
    {
        try
        {
            return await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                var result = await change(token);
                if (!result.Succeeded) return (result, false);
                await data.SaveChangesAsync(token);
                return (result, true);
            }, cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<bool>.Fail(AfterSalesErrorCodes.StaleRevision, "The refund was changed or already recorded meanwhile. Reload and try again.");
        }
    }
}
