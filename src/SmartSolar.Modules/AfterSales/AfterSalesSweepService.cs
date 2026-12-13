using SmartSolar.Modules.Scheduling.Domain;
using SmartSolar.Modules.Common.Time;
using Microsoft.Extensions.Logging;
using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Payments;
using SmartSolar.Modules.SystemSettings;

namespace SmartSolar.Modules.AfterSales;

public sealed record AfterSalesSweepResult(int ExpiredCheckouts, int ExpiredQuotations, int StartedOrActivated, int CancelledWithInstallation, int ExpiredTerms,
    int AcceptanceReminders, int EndedOnSiteWaits)
{
    public int Total => ExpiredCheckouts + ExpiredQuotations + StartedOrActivated + CancelledWithInstallation + ExpiredTerms + AcceptanceReminders + EndedOnSiteWaits;
}

/// <summary>
/// Periodic Flow 3 housekeeping, run by the background worker (and directly by tests). Each item is handled in its own short transaction;
/// a failure is logged and retried on the next run. Nothing here charges a customer or expires a request automatically:
/// <list type="bullet">
/// <item>Unpaid checkouts and quotations expire only after the provider confirmed (server-to-server) that nothing was paid; an expired
/// quotation releases its reserved disaster support and goes back to Sales.</item>
/// <item>Paid packages start when the installation is handed over and become active on their start date; UNPAID orders of an installation
/// cancelled before handover are cancelled. Paid ones are never cancelled automatically (that would owe the customer money and refunds are
/// not handled here): they stay PAID without a term until a business decision settles them.</item>
/// <item>Terms expire at their end (with one expiry reminder before it).</item>
/// <item>Acceptance reminders (silence is never acceptance). Periodic maintenance (visit notices, Sales follow-ups, visit expiry) was discontinued on
/// 2026-12-13.</item>
/// <item>A technician still waiting on site after the visit's reserved interval is checked out (the repair needs its own visit).</item>
/// </list>
/// </summary>
public sealed class AfterSalesSweepService(
    IAfterSalesUnitOfWork data,
    PaymentService payments,
    SubscriptionTerms terms,
    ISchedulingPolicyProvider policies,
    WorkingCalendar calendar,
    TimeProvider time,
    ILogger<AfterSalesSweepService> logger)
{
    public async Task<AfterSalesSweepResult> RunOnceAsync(CancellationToken cancellationToken)
    {
        var policy = await policies.GetAsync(cancellationToken);
        return new AfterSalesSweepResult(
            await ExpireCheckoutsAsync(cancellationToken),
            await ExpireQuotationsAsync(cancellationToken),
            await StartAndActivateAsync(cancellationToken),
            await CancelForCancelledInstallationsAsync(cancellationToken),
            await ExpireTermsAsync(policy, cancellationToken),
            await RemindAcceptanceAsync(policy, cancellationToken),
            await EndOnSiteWaitsAsync(cancellationToken));
    }

    // ------------------------------------------------------------------ same-visit repair

    /// <summary>A technician waiting on site whose reserved interval ended without a repair: the visit closes, a Manager plans the repair.</summary>
    private async Task<int> EndOnSiteWaitsAsync(CancellationToken cancellationToken)
    {
        var count = 0;
        foreach (var visit in await data.ListOnSiteWaitsEndedAsync(time.GetUtcNow(), cancellationToken))
        {
            count += await InTransactionAsync(async token =>
            {
                var tracked = await data.FindVisitAsync(visit.Id, true, token);
                if (tracked is null || !VisitStatuses.IsWaitingOnSite(tracked)) return false;
                var request = (await data.FindRequestAsync(tracked.RequestId, true, token))!;
                var assignment = await data.FindCurrentAssignmentAsync(tracked.Id, true, token);
                TechnicianServiceHandlers.CloseOnSiteWait(data, tracked, assignment, request, null, "the reserved visit time ended", time.GetUtcNow());
                return true;
            }, "ending an on-site wait", cancellationToken);
        }
        return count;
    }

    // ------------------------------------------------------------------ payments

    private async Task<int> ExpireCheckoutsAsync(CancellationToken cancellationToken)
    {
        var count = 0;
        var now = time.GetUtcNow();
        foreach (var subscription in (await data.ListSubscriptionsByStatusAsync([SubscriptionStatuses.AwaitingPayment], cancellationToken))
                     .Where(s => s.CheckoutExpiresAt <= now))
        {
            // Ask PayOS first: a payment that arrived (late webhook) is applied by the reconciliation, never expired away.
            if (subscription.CurrentPaymentAttemptId is { } attemptId
                && await payments.ReconcileAsync(attemptId, force: true, cancellationToken) is { } attempt
                && (attempt.Status == PaymentStatuses.Paid || PaymentStatuses.Payable.Contains(attempt.Status)))
                continue;
            count += await InTransactionAsync(async token =>
            {
                var tracked = await data.FindSubscriptionAsync(subscription.Id, true, token);
                if (tracked?.Status != SubscriptionStatuses.AwaitingPayment) return false;
                tracked.Status = SubscriptionStatuses.CheckoutExpired;
                tracked.UpdatedAt = time.GetUtcNow();
                tracked.Revision++;
                AfterSalesHistory.Record(data, EventSubjects.Subscription, tracked.Id, "CHECKOUT_EXPIRED", null, null, tracked.UpdatedAt);
                return true;
            }, "expiring a package checkout", cancellationToken);
        }
        return count;
    }

    private async Task<int> ExpireQuotationsAsync(CancellationToken cancellationToken)
    {
        var count = 0;
        foreach (var quotation in await data.ListExpiredOpenQuotationsAsync(time.GetUtcNow(), cancellationToken))
        {
            // Release reserved support only after PayOS confirmed that this quotation's checkout was not paid. A pending CASH choice is not money in
            // flight (nothing to ask a provider; CASH_PENDING is not PAID): it is withdrawn and the quotation expires as usual, so a cash choice never
            // extends a quotation or keeps disaster support reserved. Cash the technician confirmed first (PAID) keeps the quotation.
            if (quotation.CurrentPaymentAttemptId is { } attemptId
                && await payments.ReconcileAsync(attemptId, force: true, cancellationToken) is { } attempt
                && (attempt.Status == PaymentStatuses.Paid || PaymentStatuses.Payable.Contains(attempt.Status)))
            {
                if (attempt.Provider != PaymentProviders.Cash || attempt.Status == PaymentStatuses.Paid) continue;
                var withdrawn = await payments.CancelAttemptAsync(attemptId, "quotation expired before the cash was confirmed", cancellationToken);
                if (withdrawn is null || withdrawn.Status != PaymentStatuses.Cancelled) continue;
            }
            count += await InTransactionAsync(async token =>
            {
                var tracked = await data.FindQuotationAsync(quotation.Id, true, token);
                if (tracked is null || !QuotationStatuses.IsOpen(tracked.Status)) return false;
                var now = time.GetUtcNow();
                var request = (await data.FindRequestAsync(tracked.RequestId, true, token))!;
                await AfterSalesWorkflow.CloseQuotationAsync(data, tracked, QuotationStatuses.Expired, ItemStatuses.Open, null, now, token);
                var expiredItems = await data.ListItemsAsync(request.Id, true, token);
                if (request.Kind == ServiceRequestKinds.OneTimeMaintenance && expiredItems.Count == 0)
                {
                    AfterSalesWorkflow.Move(data, request, ServiceRequestStatuses.AwaitingQuotation, null, "quotation expired", now);
                    await AfterSalesWorkflow.OpenTaskAsync(data, SalesTaskTypes.MaintenanceQuotation, request.CustomerUserId, request.Id, "The quotation expired.", now, token);
                }
                else
                {
                    var items = await data.ListItemsAsync(request.Id, true, token);
                    if (request.Status is not (ServiceRequestStatuses.InProgress or ServiceRequestStatuses.Scheduled))
                        AfterSalesWorkflow.Move(data, request, AfterSalesWorkflow.NextStatus(items), null, "quotation expired", now);
                    await AfterSalesWorkflow.OpenTaskAsync(data, SalesTaskTypes.RepairQuotation, request.CustomerUserId, request.Id, "The quotation expired.", now, token);
                }
                AfterSalesHistory.Notify(data, request.CustomerUserId, "QUOTATION_EXPIRED", $"The quotation for {request.RequestNumber} expired.", now, request.Id);
                return true;
            }, "expiring a quotation", cancellationToken);
        }
        return count;
    }

    // ------------------------------------------------------------------ terms

    private async Task<int> StartAndActivateAsync(CancellationToken cancellationToken)
    {
        var count = 0;
        foreach (var subscription in await data.ListSubscriptionsByStatusAsync([SubscriptionStatuses.Paid], cancellationToken))
        {
            count += await InTransactionAsync(async token =>
            {
                var tracked = await data.FindSubscriptionAsync(subscription.Id, true, token);
                if (tracked?.Status != SubscriptionStatuses.Paid) return false;
                var now = time.GetUtcNow();
                var before = (tracked.StartsAt, tracked.Status);
                await terms.StartTermIfPossibleAsync(tracked, now, token);
                terms.ActivateIfDue(tracked, now);
                return before != (tracked.StartsAt, tracked.Status);
            }, "starting a package term", cancellationToken);
        }
        return count;
    }

    /// <summary>
    /// Unpaid package orders of a cancelled installation are cancelled. A PAID (or CANCELLATION_REQUESTED) package of a cancelled installation is
    /// left untouched: cancelling it would owe the customer money, and refunds are not handled in this system (pending business decision).
    /// </summary>
    private async Task<int> CancelForCancelledInstallationsAsync(CancellationToken cancellationToken)
    {
        var count = 0;
        var pending = await data.ListSubscriptionsByStatusAsync([SubscriptionStatuses.AwaitingPayment], cancellationToken);
        foreach (var subscription in pending.Where(s => s.StartsAt is null))
        {
            var contract = await data.GetContractAsync(subscription.ContractId, cancellationToken);
            if (contract?.ProjectStatus != InstallationStatuses.Cancelled) continue;
            count += await InTransactionAsync(async token =>
            {
                var tracked = await data.FindSubscriptionAsync(subscription.Id, true, token);
                if (tracked is null || tracked.StartsAt is not null || tracked.Status != SubscriptionStatuses.AwaitingPayment) return false;
                var now = time.GetUtcNow();
                tracked.Status = SubscriptionStatuses.Cancelled;
                tracked.CancelledAt = now;
                AfterSalesHistory.Record(data, EventSubjects.Subscription, tracked.Id, "CANCELLED_WITH_INSTALLATION", null, null, now);
                tracked.UpdatedAt = now;
                tracked.Revision++;
                return true;
            }, "cancelling unpaid packages of a cancelled installation", cancellationToken);
        }
        return count;
    }

    private async Task<int> ExpireTermsAsync(SchedulingPolicySnapshot policy, CancellationToken cancellationToken)
    {
        var count = 0;
        // Lead time of the expiry reminder (the setting keeps its historical key name).
        var noticeDays = policy.Get(AfterSalesSettingKeys.MaintenanceNoticeLeadDays);
        foreach (var subscription in await data.ListSubscriptionsByStatusAsync([SubscriptionStatuses.Active], cancellationToken))
        {
            count += await InTransactionAsync(async token =>
            {
                var tracked = await data.FindSubscriptionAsync(subscription.Id, true, token);
                if (tracked?.Status != SubscriptionStatuses.Active) return false;
                var now = time.GetUtcNow();
                if (tracked.EndsAt <= now)
                {
                    tracked.Status = SubscriptionStatuses.Expired;
                    AfterSalesHistory.Record(data, EventSubjects.Subscription, tracked.Id, "EXPIRED", null, null, now);
                }
                else if (tracked.ExpiryReminderSentAt is null && tracked.EndsAt <= now.AddDays(noticeDays))
                {
                    tracked.ExpiryReminderSentAt = now;
                    AfterSalesHistory.Notify(data, tracked.CustomerUserId, "PACKAGE_EXPIRING", $"{tracked.PackageName} ends at {DisplayTime.Format(tracked.EndsAt!.Value, calendar.TimeZone)}. Renew it to stay covered.",
                        now, subscriptionId: tracked.Id);
                }
                else
                {
                    return false;
                }
                tracked.UpdatedAt = now;
                tracked.Revision++;
                return true;
            }, "expiring a package term", cancellationToken);
        }
        return count;
    }

    // ------------------------------------------------------------------ customer reminders

    /// <summary>Completed work waits for the customer: remind them every response period and let Sales follow up. Never auto-accepted.</summary>
    private async Task<int> RemindAcceptanceAsync(SchedulingPolicySnapshot policy, CancellationToken cancellationToken)
    {
        var count = 0;
        var now = time.GetUtcNow();
        var wait = TimeSpan.FromHours(policy.Get(AfterSalesSettingKeys.CustomerResponseHours));
        foreach (var request in (await data.ListRequestsAsync(new RequestFilter(Status: ServiceRequestStatuses.PendingCustomerAcceptance), cancellationToken))
                     .Where(r => (r.LastAcceptanceReminderAt ?? r.AcceptanceRequestedAt) is { } last && last + wait <= now))
        {
            count += await InTransactionAsync(async token =>
            {
                var tracked = (await data.FindRequestAsync(request.Id, true, token))!;
                if (tracked.Status != ServiceRequestStatuses.PendingCustomerAcceptance) return false;
                var at = time.GetUtcNow();
                tracked.LastAcceptanceReminderAt = at;
                tracked.UpdatedAt = at;
                tracked.Revision++;
                AfterSalesHistory.Notify(data, tracked.CustomerUserId, "ACCEPTANCE_REMINDER",
                    tracked.Outcome == ServiceOutcomes.ReturnedUnrepaired
                        ? $"Please confirm that you received the device(s) of {tracked.RequestNumber} returned unrepaired."
                        : $"Please accept or reject the result of {tracked.RequestNumber}.", at, tracked.Id);
                await AfterSalesWorkflow.OpenTaskAsync(data, SalesTaskTypes.AcceptanceFollowUp, tracked.CustomerUserId, tracked.Id,
                    "The customer has not answered the completion yet.", at, token);
                return true;
            }, "sending an acceptance reminder", cancellationToken);
        }
        return count;
    }

    private async Task<int> InTransactionAsync(Func<CancellationToken, Task<bool>> work, string what, CancellationToken cancellationToken)
    {
        try
        {
            return await data.ExecuteInTransactionAsync<bool>(async token =>
            {
                if (!await work(token)) return (false, false);
                await data.SaveChangesAsync(token);
                return (true, true);
            }, cancellationToken) ? 1 : 0;
        }
        catch (PersistenceConflictException)
        {
            return 0;   // a user changed the row at the same moment: the next run sees the new state
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "After-sales sweep failed while {What}.", what);
            return 0;
        }
    }
}
