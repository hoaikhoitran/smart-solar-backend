using SmartSolar.Modules.Payments;

namespace SmartSolar.Modules.AfterSales;

/// <summary>
/// Applies the after-sales lines of a verified PayOS payment, inside the payment confirmation transaction (so every line is applied once).
/// A line is valid only when its package / quotation still waits for exactly this checkout and the provider-confirmed transaction time is
/// within the checkout deadline (a late webhook is not a late payment). Money that cannot be applied is never ignored: the line is marked
/// REVIEW_REQUIRED and the money is recorded as an <see cref="UnappliedPayment"/> (a record, not a refund: SmartSolar does not refund in the application).
/// </summary>
public sealed class AfterSalesPaymentSettlement(IAfterSalesUnitOfWork data, SubscriptionTerms terms) : IPaymentItemSettlement
{
    public async Task SettleAsync(PaymentAttempt attempt, IReadOnlyList<PaymentAttemptItem> items, DateTimeOffset providerPaidAt, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            var problem = item.SubscriptionId is { } subscriptionId
                ? await SettleSubscriptionAsync(attempt, subscriptionId, providerPaidAt, now, cancellationToken)
                : item.QuotationId is { } quotationId
                    ? await SettleQuotationAsync(attempt, quotationId, providerPaidAt, now, cancellationToken)
                    : "Unknown payment line.";
            if (problem is null)
            {
                item.Status = PaymentItemStatuses.Settled;
                continue;
            }
            item.Status = PaymentItemStatuses.ReviewRequired;
            item.Note = problem.Length <= 300 ? problem : problem[..300];
            Record(new UnappliedPayment
            {
                Id = Guid.NewGuid(), PaymentAttemptId = attempt.Id, PaymentAttemptItemId = item.Id, CustomerUserId = attempt.CustomerUserId,
                ContractId = item.ContractId ?? attempt.ContractId, SubscriptionId = item.SubscriptionId, QuotationId = item.QuotationId, Amount = item.Amount,
                Reason = Text.Trim($"Payment received but not applied: {problem}", 1000)!, RecordedAt = now,
            }, now);
        }
    }

    public async Task<string?> CashSettlementProblemAsync(PaymentAttempt attempt, IReadOnlyList<PaymentAttemptItem> items, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            if (item.SubscriptionId is { } subscriptionId)
            {
                var subscription = await data.FindSubscriptionAsync(subscriptionId, true, cancellationToken);

if (subscription is null ||
    subscription.CurrentPaymentAttemptId != attempt.Id ||
    subscription.Status is not
        (SubscriptionStatuses.AwaitingPayment or
         SubscriptionStatuses.CheckoutExpired))
{
    return "The package order no longer waits for this cash payment.";
}

if (subscription.Kind == ServicePackageKinds.WarrantyExtension)
{
    await data.LockContractAsync(
        subscription.ContractId, cancellationToken);

    var allocations =
        await data.ListCoverageAllocationsAsync(
            [subscription.Id], cancellationToken);

    var conflict = await PanelCoverageRules.ConflictAsync(
        data,
        subscription,
        allocations,
        now,
        now,
        cancellationToken);

    if (conflict is not null)
        return conflict;
}

            }
            else if (item.QuotationId is { } quotationId)
            {
                var quotation = await data.FindQuotationAsync(quotationId, true, cancellationToken);
                if (quotation is null || quotation.CurrentPaymentAttemptId != attempt.Id)
                    return "The quotation no longer waits for this cash payment.";
                if (quotation.Status != QuotationStatuses.Accepted) return $"The quotation is {quotation.Status}.";
                // CASH_PENDING is not PAID: the quotation's own validity is not extended by a cash choice.
                if (quotation.ExpiresAt <= now) return "The quotation expired before the cash receipt was confirmed; a new quotation is needed.";
            }
        }
        return null;
    }

    public Task RecordUnappliedPaymentAsync(PaymentAttempt attempt, decimal amount, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Record(new UnappliedPayment
        {
            Id = Guid.NewGuid(), PaymentAttemptId = attempt.Id, CustomerUserId = attempt.CustomerUserId, ContractId = attempt.ContractId, Amount = amount,
            Reason = Text.Trim($"Payment {attempt.OrderCode} received but not applied: {reason}", 1000)!, RecordedAt = now,
        }, now);
        return Task.CompletedTask;
    }

    /// <summary>Records money received but not applied, with an audit event; nothing else happens to it in the application.</summary>
    private void Record(UnappliedPayment money, DateTimeOffset now)
    {
        data.Add(money);
        AfterSalesHistory.Record(data, EventSubjects.UnappliedPayment, money.Id, "PAYMENT_NOT_APPLIED", null, $"{money.Amount:0} VND: {money.Reason}", now);
    }

    private async Task<string?> SettleSubscriptionAsync(PaymentAttempt attempt, Guid subscriptionId, DateTimeOffset providerPaidAt, DateTimeOffset now, CancellationToken token)
    {
        var subscription = await data.FindSubscriptionAsync(subscriptionId, true, token);
        if (subscription is null) return "The package order no longer exists.";
        if (subscription.CurrentPaymentAttemptId != attempt.Id) return "The package order belongs to another checkout.";
        if (subscription.Status is not (SubscriptionStatuses.AwaitingPayment or SubscriptionStatuses.CheckoutExpired))
            return $"The package order is {subscription.Status}.";
        // An online link has a deadline; a CASH choice has none (it holds the contract's payable slot until a Manager/Admin confirms or the
        // customer withdraws it), so a cash receipt confirmed after the online checkout window is still on time.
        if (attempt.Provider != PaymentProviders.Cash && providerPaidAt > (subscription.CheckoutExpiresAt ?? attempt.ExpiresAt))
            return "The payment was made after the checkout expired.";
        // Per-panel coverage: the units must still be free (an expired reservation may have been taken by another purchase meanwhile).
        if (subscription.CoverageScope == CoverageScopes.Panel)
        {
            await data.LockContractAsync(subscription.ContractId, token);
            var from = subscription.RenewsSubscriptionId is { } renewedId && await data.FindSubscriptionAsync(renewedId, false, token) is { EndsAt: { } end } && end > now
                ? end : now;
            var allocations = await data.ListCoverageAllocationsAsync([subscription.Id], token);
            if (await PanelCoverageRules.ConflictAsync(data, subscription, allocations, from, now, token) is { } conflict)
                return $"The panel coverage can no longer be granted: {conflict}";
            // Full-contract disaster protection: granted only if the paid order still covers every eligible panel (a panel added, replaced or confirmed
            // broken between the checkout and the payment leaves the money for review instead of granting partial cover).
            if (subscription.Kind == ServicePackageKinds.DisasterProtection && subscription.ProjectId is { } projectId
                && !PanelCoverageRules.CoversEveryEligiblePanel(allocations, await PanelCoverageRules.SellablePanelsAsync(data, projectId, token)))
                return "The panel coverage can no longer be granted: the eligible panels of the contract changed since the checkout; disaster protection covers every eligible panel.";
        }
        else
        {
            // Installation-wide term: never granted over per-panel coverage of the same kind bought meanwhile (no double coverage of a panel).
            await data.LockContractAsync(subscription.ContractId, token);
            if (await PanelCoverageRules.AnyPanelHoldingAsync(data, subscription.ContractId, subscription.Kind, now, token))
                return $"Per-panel {subscription.Kind} coverage of this installation is in force or pending; the installation-wide term would overlap it.";
        }
        subscription.Status = SubscriptionStatuses.Paid;
        subscription.PaidAt = providerPaidAt;
        subscription.UpdatedAt = now;
        subscription.Revision++;
        AfterSalesHistory.Record(data, EventSubjects.Subscription, subscription.Id, "PAID", null, $"{subscription.Price:0} VND verified", now);
        AfterSalesHistory.Notify(data, subscription.CustomerUserId, "PACKAGE_PAID", $"Payment received for {subscription.PackageName}.", now, subscriptionId: subscription.Id);
        // Starts and activates now when the installation is already handed over; otherwise the worker does it at handover.
        await terms.StartTermIfPossibleAsync(subscription, now, token);
        return null;
    }

    private async Task<string?> SettleQuotationAsync(PaymentAttempt attempt, Guid quotationId, DateTimeOffset providerPaidAt, DateTimeOffset now, CancellationToken token)
    {
        var quotation = await data.FindQuotationAsync(quotationId, true, token);
        if (quotation is null) return "The quotation no longer exists.";
        if (quotation.CurrentPaymentAttemptId != attempt.Id) return "The quotation belongs to another checkout.";
        if (quotation.Status != QuotationStatuses.Accepted) return $"The quotation is {quotation.Status}.";
        if (providerPaidAt > quotation.ExpiresAt) return "The payment was made after the quotation expired.";
        var request = (await data.FindRequestAsync(quotation.RequestId, true, token))!;
        await AfterSalesWorkflow.MarkQuotationPaidAsync(data, quotation, request, null, providerPaidAt, now, token);
        AfterSalesHistory.Notify(data, request.CustomerUserId, "QUOTATION_PAID", $"Payment received for {request.RequestNumber}.", now, request.Id);
        return null;
    }
}
