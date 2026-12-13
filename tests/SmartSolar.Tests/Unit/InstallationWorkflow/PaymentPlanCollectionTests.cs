using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Common.Paging;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.PaymentPlanFlow;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Overdue balance → one customer notice recorded in contract_installment.overdue_notified_at (collection cases were retired on 2026-12-13; nothing automatic
/// on money or assets), late payment, staff directory, finance overview.
/// </summary>
public sealed class PaymentPlanCollectionTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(Agreed Flow, DateTimeOffset DueAt)> BalanceDueAsync(InstallationWorkflowTestContext ctx, string customer = "Customer")
    {
        var flow = await AgreedAsync(ctx, customer);
        var projectId = await CompletionReportedAsync(ctx, flow);
        await AcceptAsync(ctx, flow, projectId);
        return (flow, (await InstallmentAsync(ctx, flow.ContractId, 2)).DueAt!.Value);
    }

    [Fact]
    public async Task OVERDUE_sweep_notifies_the_customer_once_only_after_the_deadline_and_never_twice()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, due) = await BalanceDueAsync(ctx);
        var ledger = ctx.Ledger();

        ctx.Clock.Now = due;                                           // exactly at the deadline: on time
        Assert.Equal(0, await ledger.SweepOverdueAsync(50, None));
        Assert.Null((await InstallmentAsync(ctx, flow.ContractId, 2)).OverdueNotifiedAt);
        ctx.Clock.Now = due.AddSeconds(1);
        Assert.Equal(1, await ledger.SweepOverdueAsync(50, None));
        Assert.Equal(0, await ledger.SweepOverdueAsync(50, None));      // one notice per installment
        ctx.Clock.Now = due.AddDays(3);
        Assert.Equal(0, await ledger.SweepOverdueAsync(50, None));      // still overdue days later: never notified again
        // Overdue is information: the installment stays DUE (payable) with its deadline, the contract stays SIGNED, no money or ownership action.
        var balance = await InstallmentAsync(ctx, flow.ContractId, 2);
        Assert.Equal((InstallmentStatuses.Due, due, due.AddSeconds(1)), (balance.Status, balance.DueAt!.Value, balance.OverdueNotifiedAt!.Value));
        var view = await StaffViewAsync(ctx, flow.ContractId);
        Assert.Equal((ContractStatuses.Signed, PaymentPlanStages.BalanceOverdue, OwnershipStatuses.Retained, true),
            (view.Status, view.PaymentPlan!.Stage, view.PaymentPlan.OwnershipStatus, view.PaymentPlan.Overdue));
        Assert.Equal(due.AddSeconds(1), view.PaymentPlan.Installments.Single(i => i.Sequence == 2).OverdueNotifiedAt);
        Assert.Single(PaymentPlanWorkflowTests.CustomerNotificationTypesSeen(ctx, flow.CustomerId),
            t => t == SmartSolar.Modules.Common.Notifications.CustomerNotificationTypes.ContractBalanceOverdue);
        Assert.Single(view.Events!, e => e.EventType == "INSTALLMENT_OVERDUE");
    }

    [Fact]
    public async Task LATE_balance_is_accepted_and_flagged_late_after_the_overdue_notice()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, due) = await BalanceDueAsync(ctx);
        ctx.Clock.Now = due.AddDays(2);
        Assert.Equal(1, await ctx.Ledger().SweepOverdueAsync(50, None));
        await PayCashAsync(ctx, flow, 2, InstallmentPayer.Customer);

        var balance = await InstallmentAsync(ctx, flow.ContractId, 2);
        Assert.Equal((InstallmentStatuses.Paid, true), (balance.Status, balance.PaidLate));
        Assert.NotNull(balance.OverdueNotifiedAt);                     // the notice stays as history
        var view = await StaffViewAsync(ctx, flow.ContractId);
        Assert.Equal((ContractStatuses.Paid, PaymentPlanStages.FullyPaid, false), (view.Status, view.PaymentPlan!.Stage, view.PaymentPlan.Overdue));
        Assert.Contains(view.Events!, e => e.EventType == "BALANCE_PAID" && e.Detail!.Contains("LATE"));
        Assert.Equal(0, await ctx.Ledger().SweepOverdueAsync(50, None));
    }

    [Fact]
    public async Task DIRECTORY_staff_read_every_contract_with_filters_search_and_debt_figures()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (overdue, due) = await BalanceDueAsync(ctx, "Overdue customer");
        var fresh = await AgreedAsync(ctx, "Fresh customer");
        ctx.Clock.Now = SchedulingTestContext.DefaultNow.ToUniversalTime();
        var legacy = await SimplifiedFlowFixture.SignedAsync(ctx, "Legacy customer");
        ctx.Clock.Now = due.AddHours(1);
        var directory = ctx.Directory();

        var all = (await directory.PageAsync(new ContractListFilter(), new PageRequest(1, 20), None)).Value!;
        Assert.Equal(3, all.TotalItems);
        var row = all.Items.Single(i => i.ContractId == overdue.ContractId);
        var split = PaymentPlanCalculator.Split(row.TotalAmount)!;
        Assert.Equal((split.Deposit, split.Balance, true, false, true, PaymentPlanStages.BalanceOverdue, OwnershipStatuses.Retained),
            (row.Paid, row.Outstanding, row.DepositPaid, row.FullyPaid, row.Overdue, row.Stage, row.OwnershipStatus));
        Assert.NotNull(row.ProjectId);
        var legacyRow = all.Items.Single(i => i.ContractId == legacy.Contract.ContractId);
        Assert.Equal((null, 0m, legacyRow.TotalAmount, OwnershipStatuses.NotApplicable), (legacyRow.PaymentPlan, legacyRow.Paid, legacyRow.Outstanding, legacyRow.OwnershipStatus));

        Assert.Equal(new[] { overdue.ContractId }, (await directory.PageAsync(new ContractListFilter(Overdue: true), new PageRequest(1, 20), None)).Value!.Items.Select(i => i.ContractId));
        Assert.Equal(new[] { fresh.ContractId }, (await directory.PageAsync(new ContractListFilter(CustomerUserId: fresh.CustomerId), new PageRequest(1, 20), None)).Value!.Items.Select(i => i.ContractId));
        Assert.Equal(new[] { legacy.Contract.ContractId }, (await directory.PageAsync(new ContractListFilter(PaymentPlan: "LEGACY"), new PageRequest(1, 20), None)).Value!.Items.Select(i => i.ContractId));
        Assert.Equal(new[] { overdue.ContractId }, (await directory.PageAsync(new ContractListFilter(Search: "overdue CUST"), new PageRequest(1, 20), None)).Value!.Items.Select(i => i.ContractId));
        Assert.Equal(new[] { fresh.ContractId }, (await directory.PageAsync(new ContractListFilter(Search: (await ctx.Db.CustomerContracts.SingleAsync(c => c.Id == fresh.ContractId)).ContractNumber[^4..]),
            new PageRequest(1, 20), None)).Value!.Items.Select(i => i.ContractId));
        var page = (await directory.PageAsync(new ContractListFilter(), new PageRequest(2, 2), None)).Value!;
        Assert.Equal((1, 3, 2), (page.Items.Count, page.TotalItems, page.TotalPages));
        Assert.Equal(CommonErrorCodes.ValidationFailed, (await directory.PageAsync(new ContractListFilter(Status: "LOST"), new PageRequest(1, 20), None)).ErrorCode);

        // Any staff reader reads any contract (no ownership); customers only their own.
        var sales = await ctx.Scheduling.SeedSalesAsync("Unrelated sales");
        Assert.True((await ctx.Contracts().GetForStaffAsync(sales.Id, false, fresh.ContractId, None)).Succeeded);
        Assert.Equal(ContractErrorCodes.NotFound, (await ctx.Contracts().GetForCustomerAsync(fresh.CustomerId, overdue.ContractId, None)).ErrorCode);
        Assert.Equal(new[] { fresh.ContractId }, (await ctx.Contracts().ListForCustomerAsync(fresh.CustomerId, None)).Select(c => c.ContractId));
    }

    [Fact]
    public async Task FINANCE_overview_counts_applied_money_once_and_never_pending_or_unapplied_money()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (accepted, due) = await BalanceDueAsync(ctx, "Accepted customer");
        var signed = await AgreedAsync(ctx, "Deposit customer");
        await PayOnlineAsync(ctx, signed, 1);
        var pending = await AgreedAsync(ctx, "Pending customer");
        await SignedAsync(ctx, pending);   // Business V4: the deposit opens after both signatures
        // A pending cash choice (not confirmed) and a wrong-amount online payment.
        Assert.True((await ctx.InstallmentPayments().StartAsync(InstallmentPayer.Technician, pending.TechnicianId, pending.ContractId, 1, "CASH", None)).Succeeded);
        var other = await AgreedAsync(ctx, "Wrong amount customer");
        await SignedAsync(ctx, other);
        var qr = (await ctx.InstallmentPayments().StartAsync(InstallmentPayer.Technician, other.TechnicianId, other.ContractId, 1, "ONLINE", None)).Value!.Current!;
        await ctx.PaymentsWithSchedule().HandleWebhookAsync(ctx.PayOs.Webhook(qr.OrderCode, (long)qr.Amount + 5, "FT-OVER"), None);
        ctx.Clock.Now = due.AddHours(1);

        var today = DateOnly.FromDateTime(ctx.Clock.GetUtcNow().UtcDateTime);
        var overview = (await ctx.Finance().GetAsync(today.AddDays(-60), today, null, None)).Value!;
        decimal Deposit(Agreed f) => ctx.Db.ContractInstallments.AsNoTracking().Single(i => i.ContractId == f.ContractId && i.Sequence == 1).Amount;
        decimal Balance(Agreed f) => ctx.Db.ContractInstallments.AsNoTracking().Single(i => i.ContractId == f.ContractId && i.Sequence == 2).Amount;

        Assert.Equal(4, overview.PaymentPlanContracts.Count);
        Assert.Equal((2, Deposit(accepted) + Deposit(signed)), (overview.DepositsPaid.Count, overview.DepositsPaid.Amount));
        Assert.Equal((2, Deposit(accepted) + Deposit(signed)), (overview.DepositsCollected.Count, overview.DepositsCollected.Amount));
        Assert.Equal((2, Deposit(pending) + Deposit(other)), (overview.DepositsDue.Count, overview.DepositsDue.Amount));
        Assert.Equal((1, Balance(accepted)), (overview.BalancesOverdue.Count, overview.BalancesOverdue.Amount));
        Assert.Equal(0, overview.BalancesDue.Count);
        Assert.Equal((1, Balance(accepted)), (overview.AcceptedUnpaid.Count, overview.AcceptedUnpaid.Amount));
        Assert.Equal(0, overview.BalancesCollected.Count);
        // PayOS deposit online, cash deposit by the Manager: each counted once under its method; the pending cash choice is not collected.
        Assert.Equal(Deposit(signed), overview.InstallmentsCollectedByMethod.Single(b => b.Key == "ONLINE").Amount);
        Assert.Equal(Deposit(accepted), overview.InstallmentsCollectedByMethod.Single(b => b.Key == "CASH").Amount);
        // The wrong-amount money is unapplied (manual handling), never collected.
        Assert.Equal((1, Deposit(other) + 5), (overview.Unapplied.Count, overview.Unapplied.Amount));
        var totalPlan = overview.PaymentPlanContracts.Amount;
        Assert.Equal(totalPlan - overview.DepositsPaid.Amount - overview.BalancesPaid.Amount, overview.Outstanding.Amount);
        Assert.Equal(CommonErrorCodes.ValidationFailed, (await ctx.Finance().GetAsync(today, today.AddDays(-1), null, None)).ErrorCode);
        // Zone filter: only contracts with an installation project in that zone.
        var zone = (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync()).OperationalZoneId;
        var zoned = (await ctx.Finance().GetAsync(today.AddDays(-60), today, zone, None)).Value!;
        Assert.Equal(zone is null ? 0 : 1, zoned.PaymentPlanContracts.Count);
    }
}
