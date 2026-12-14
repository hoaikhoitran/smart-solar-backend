using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.SimplifiedFlowFixture;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Flow 2 payment scenarios that complete the Normal / Abnormal / Boundary coverage (2026-12-14 unit-test expansion): the assigned technician's direct
/// cash confirmation of the 30 % deposit after both signatures, the staff confirmation of an on-site cash quotation, and the overdue-balance sweep.
/// Test names carry the scenario kind (<c>_N_</c>, <c>_A_</c>, <c>_B_</c>). Production handlers on SQLite with a fixed clock; data is SYNTHETIC.
/// </summary>
public sealed class PaymentClosureTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>Signed by both parties, the technician opened the CASH payment of the deposit: the flow and the pending attempt.</summary>
    private static async Task<(PaymentPlanFlow.Agreed Flow, Guid AttemptId, ContractInstallment Deposit)> DepositCashOpenedAsync(InstallationWorkflowTestContext ctx)
    {
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var attemptId = await TechnicianCashConfirmationTests.CashChosenAsync(ctx, flow, 1);
        return (flow, attemptId, await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1));
    }

    [Fact]
    public async Task InstallmentConfirmCash_N_the_assigned_technician_confirms_the_deposit_and_the_contract_becomes_ready_for_installation()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, attemptId, deposit) = await DepositCashOpenedAsync(ctx);

        var confirmed = await ctx.InstallmentPayments().ConfirmCashAsync(flow.TechnicianId, flow.ContractId, 1, attemptId,
            new TechnicianCashConfirmation(deposit.Amount, "PT-DEPOSIT-0001", "Khách trả đủ tiền mặt"), None);

        Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);
        Assert.Equal((InstallmentStatuses.Paid, InstallmentPaymentStates.Paid), (confirmed.Value!.InstallmentStatus, confirmed.Value.PaymentState));
        var attempt = await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId);
        Assert.Equal((PaymentStatuses.Paid, (decimal?)deposit.Amount, "PT-DEPOSIT-0001", (Guid?)flow.TechnicianId),
            (attempt.Status, attempt.AmountPaid, attempt.ProviderReference, attempt.ConfirmedByUserId));
        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        Assert.Equal(attempt.PaidAt, contract.DepositPaidAt);
        Assert.True(ContractStatuses.IsReadyForInstallation(contract));
    }

    [Fact]
    public async Task InstallmentConfirmCash_B_a_reference_of_exactly_100_characters_is_kept_and_101_characters_are_refused()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, attemptId, deposit) = await DepositCashOpenedAsync(ctx);
        var reference = "PT-" + new string('9', 96) + "Z";                                    // 100 characters

        var tooLong = await ctx.InstallmentPayments().ConfirmCashAsync(flow.TechnicianId, flow.ContractId, 1, attemptId,
            new TechnicianCashConfirmation(deposit.Amount, reference + "0", null), None);
        Assert.Equal(CommonErrorCodes.ValidationFailed, tooLong.ErrorCode);
        Assert.Equal(PaymentStatuses.Pending, (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId)).Status);

        var confirmed = await ctx.InstallmentPayments().ConfirmCashAsync(flow.TechnicianId, flow.ContractId, 1, attemptId,
            new TechnicianCashConfirmation(deposit.Amount, "  " + reference + "  ", null), None);

        Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);
        Assert.Equal(reference, (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId)).ProviderReference);
    }

    [Fact]
    public async Task ConfirmCashAttempt_B_a_receipt_reference_of_exactly_100_characters_confirms_the_on_site_cash_and_101_are_refused()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var cart = await IssuedAsync(ctx);
        await ctx.EnsureInstallationWarrantyOptionAsync();
        await AgreedAsync(ctx, cart, "agreed at home");
        var opened = (await ctx.OnSitePayments().StartAsync(cart.TechnicianId, cart.Quotation.QuotationId, "CASH", None)).Value!;
        var attemptId = opened.Current!.PaymentAttemptId;
        var manager = await ctx.Scheduling.Inner.SeedUserAsync("Manager");
        var evidence = await ctx.VerifiedFileAsync(manager.Id, FilePurposes.PaymentEvidence);
        var receipt = "R" + new string('0', 98) + "9";                                          // 100 characters

        Assert.Equal(CommonErrorCodes.ValidationFailed, (await ctx.PaymentsWithCash().ConfirmCashAttemptAsync(manager.Id, attemptId,
            new CashConfirmation(opened.Amount, receipt + "1", evidence, null), None)).ErrorCode);
        Assert.Equal(0, await ctx.Db.CustomerContracts.CountAsync());

        var confirmed = await ctx.PaymentsWithCash().ConfirmCashAttemptAsync(manager.Id, attemptId, new CashConfirmation(opened.Amount, receipt, evidence, null), None);

        Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);
        var attempt = await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId);
        Assert.Equal((PaymentStatuses.Paid, (Guid?)manager.Id), (attempt.Status, attempt.ConfirmedByUserId));
        Assert.Equal(1, await ctx.Db.CustomerContracts.CountAsync());                          // the paid quotation creates its contract once
    }

    [Fact]
    public async Task SweepOverdue_A_a_non_positive_limit_still_notifies_one_overdue_balance_and_never_twice()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        var projectId = await PaymentPlanFlow.CompletionReportedAsync(ctx, flow);
        await PaymentPlanFlow.AcceptAsync(ctx, flow, projectId);
        var balance = await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 2);
        ctx.Clock.Now = balance.DueAt!.Value.AddMinutes(1);

        Assert.Equal(1, await ctx.Ledger().SweepOverdueAsync(0, None));                         // clamped to one item, not "nothing"
        Assert.Equal(0, await ctx.Ledger().SweepOverdueAsync(-5, None));                        // already notified: never twice

        Assert.NotNull((await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 2)).OverdueNotifiedAt);
        Assert.Single(await ctx.Db.ContractEvents.AsNoTracking().Where(e => e.ContractId == flow.ContractId && e.EventType == "INSTALLMENT_OVERDUE").ToListAsync());
    }

    /// <summary>A 30/70 contract accepted by the customer: the 70 % balance is due; returns the flow and the balance installment.</summary>
    private static async Task<(PaymentPlanFlow.Agreed Flow, ContractInstallment Balance)> BalanceDueAsync(InstallationWorkflowTestContext ctx)
    {
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        var projectId = await PaymentPlanFlow.CompletionReportedAsync(ctx, flow);
        await PaymentPlanFlow.AcceptAsync(ctx, flow, projectId);
        return (flow, await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 2));
    }

    [Fact]
    public async Task SweepOverdue_N_an_unpaid_balance_past_its_deadline_is_notified_to_the_customer_once()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, balance) = await BalanceDueAsync(ctx);
        ctx.Clock.Now = balance.DueAt!.Value.AddHours(2);

        var notified = await ctx.Ledger().SweepOverdueAsync(50, None);

        Assert.Equal(1, notified);
        Assert.Equal(ctx.Clock.GetUtcNow(), (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 2)).OverdueNotifiedAt);
        Assert.Contains(await ctx.Db.AfterSalesNotifications.AsNoTracking().Where(n => n.RecipientUserId == flow.CustomerId).Select(n => n.Type).ToListAsync(),
            t => t == SmartSolar.Modules.Common.Notifications.CustomerNotificationTypes.ContractBalanceOverdue);
    }

    [Fact]
    public async Task SweepOverdue_B_a_balance_is_not_overdue_at_its_exact_deadline_and_is_one_second_later()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, balance) = await BalanceDueAsync(ctx);

        ctx.Clock.Now = balance.DueAt!.Value;
        Assert.Equal(0, await ctx.Ledger().SweepOverdueAsync(50, None));
        Assert.Null((await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 2)).OverdueNotifiedAt);

        ctx.Clock.Now = balance.DueAt.Value.AddSeconds(1);
        Assert.Equal(1, await ctx.Ledger().SweepOverdueAsync(50, None));
    }
}
