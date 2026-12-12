using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.SchedulingTestContext;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Business V4 (2026-12-12) — direct cash confirmation of 30/70 installments by the assigned technician (replaces the technician receipt + Sales review of
/// 2026-11-27): the customer chooses CASH, the technician who made the on-site sale receives the money and confirms it; the installment is settled at once
/// with its side effects (deposit → installation eligibility; balance → fully paid). No receipt, no Sales/Admin approval. 30/70 amounts, PayOS and bundled
/// package allocations unchanged. Production handlers on SQLite.
/// </summary>
public sealed class TechnicianCashConfirmationTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>Signed by both parties (the deposit is payable), then CASH opened by the technician: the pending attempt id.</summary>
    internal static async Task<Guid> CashChosenAsync(InstallationWorkflowTestContext ctx, PaymentPlanFlow.Agreed flow, int sequence)
    {
        var opened = await ctx.InstallmentPayments().StartAsync(InstallmentPayer.Technician, flow.TechnicianId, flow.ContractId, sequence, "CASH", None);
        Assert.True(opened.Succeeded, opened.ErrorCode + " " + opened.Message);
        Assert.Equal(InstallmentPaymentStates.AwaitingCashConfirmation, opened.Value!.PaymentState);
        return opened.Value.Current!.PaymentAttemptId;
    }

    internal static Task<OperationResult<InstallmentPaymentView>> ConfirmAsync(InstallationWorkflowTestContext ctx, PaymentPlanFlow.Agreed flow, int sequence, Guid attemptId,
        decimal amount, string? reference = null, Guid? technician = null, string? note = "Khách trả đủ tiền mặt")
        => ctx.InstallmentPayments().ConfirmCashAsync(technician ?? flow.TechnicianId, flow.ContractId, sequence, attemptId,
            new TechnicianCashConfirmation(amount, reference, note), None);

    private static string Reference() => $"PT-{Guid.NewGuid():N}"[..20];

    /// <summary>Legacy data from before Business V4: an installment receipt SUBMITTED for a Sales review (written directly; no API writes receipts any more).</summary>
    internal static async Task<CashReceiptSubmission> LegacyReceiptAsync(InstallationWorkflowTestContext ctx, PaymentPlanFlow.Agreed flow, int sequence, Guid attemptId, string number)
    {
        var installment = await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, sequence);
        var receipt = new CashReceiptSubmission
        {
            Id = Guid.NewGuid(), PaymentAttemptId = attemptId, Kind = CashReceiptKinds.Installment, ContractId = flow.ContractId, ContractInstallmentId = installment.Id,
            Amount = installment.Amount, ReceiptNumber = number, CollectedByUserId = flow.TechnicianId, CollectedAt = ctx.Clock.GetUtcNow(),
            EvidenceFileId = await ctx.VerifiedFileAsync(flow.TechnicianId, FilePurposes.PaymentEvidence), Status = CashReceiptStatuses.Submitted,
            SubmittedAt = ctx.Clock.GetUtcNow(), Revision = 1,
        };
        ctx.Db.CashReceiptSubmissions.Add(receipt);
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        return receipt;
    }

    [Fact]
    public async Task CASH01_the_assigned_technician_confirms_the_30_percent_deposit_after_both_signatures_and_the_contract_becomes_installable()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        // Before both signatures the deposit cannot be paid, in cash or online.
        Assert.Equal(PaymentPlanErrorCodes.InstallmentNotPayable,
            (await ctx.InstallmentPayments().StartAsync(InstallmentPayer.Technician, flow.TechnicianId, flow.ContractId, 1, "CASH", None)).ErrorCode);
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var attemptId = await CashChosenAsync(ctx, flow, 1);
        var deposit = await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1);
        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        Assert.Equal(Math.Round(contract.TotalAmount * 0.30m, 0), deposit.Amount);   // 30 % of the full total, unchanged
        Assert.Equal((ContractStatuses.Signed, (DateTimeOffset?)null), (contract.Status, contract.DepositPaidAt));

        ctx.Clock.Now = ctx.Clock.GetUtcNow().AddMinutes(10);
        var reference = Reference();
        var confirmed = await ConfirmAsync(ctx, flow, 1, attemptId, deposit.Amount, $"  {reference} ");
        Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);
        Assert.Equal((InstallmentStatuses.Paid, InstallmentPaymentStates.Paid), (confirmed.Value!.InstallmentStatus, confirmed.Value.PaymentState));

        var attempt = await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId);
        Assert.Equal((PaymentStatuses.Paid, (decimal?)deposit.Amount, reference, (Guid?)flow.TechnicianId, (Guid?)null, "Khách trả đủ tiền mặt"),
            (attempt.Status, attempt.AmountPaid, attempt.ProviderReference, attempt.ConfirmedByUserId, attempt.EvidenceFileId, attempt.ConfirmationNote));
        Assert.Equal(ctx.Clock.GetUtcNow(), attempt.PaidAt);
        var events = await ctx.Db.PaymentEvents.AsNoTracking().Where(e => e.PaymentAttemptId == attemptId).ToListAsync();
        var cashEvent = Assert.Single(events, e => e.EventType == "CASH_CONFIRMED");
        Assert.Equal(PaymentSources.Technician, cashEvent.Source);
        Assert.Contains(flow.TechnicianId.ToString(), cashEvent.Detail);
        Assert.Equal(0, await ctx.Db.CashReceiptSubmissions.CountAsync());   // no receipt, no review queue

        deposit = await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1);
        Assert.Equal((InstallmentStatuses.Paid, (Guid?)attemptId), (deposit.Status, deposit.SettledPaymentAttemptId));
        contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        Assert.Equal(ContractStatuses.Signed, contract.Status);   // fully signed ≠ fully paid: status unchanged by the deposit
        Assert.Equal(attempt.PaidAt, contract.DepositPaidAt);
        var plan = (await PaymentPlanFlow.StaffViewAsync(ctx, flow.ContractId)).PaymentPlan!;
        Assert.Equal((PaymentPlanStages.ReadyForInstallation, true, true, false), (plan.Stage, plan.DepositPaid, plan.ReadyForInstallation, plan.FullyPaid));
        Assert.Equal(InstallmentStatuses.Pending, plan.Installments.Single(i => i.Sequence == 2).Status);   // 70 % still closed until acceptance
        Assert.Contains(await ctx.Db.AfterSalesNotifications.AsNoTracking().Where(n => n.RecipientUserId == flow.CustomerId).Select(n => n.Type).ToListAsync(),
            t => t == SmartSolar.Modules.Common.Notifications.CustomerNotificationTypes.ContractDepositReceived);
        // The customer sees the payment, never the confirming technician's internal data.
        var customerView = (await ctx.InstallmentPayments().GetAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, None)).Value!;
        Assert.Equal(InstallmentPaymentStates.Paid, customerView.PaymentState);
        Assert.Null(customerView.CashReceipts);
    }

    [Fact]
    public async Task CASH02_invalid_input_is_refused_with_field_errors_and_nothing_is_paid()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var attemptId = await CashChosenAsync(ctx, flow, 1);
        var amount = (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Amount;

        async Task FieldAsync(string field, Task<OperationResult<InstallmentPaymentView>> call)
        {
            var result = await call;
            Assert.Equal("VALIDATION_FAILED", result.ErrorCode);
            Assert.Contains(field, ((IDictionary<string, string[]>)result.Details!).Keys);
        }
        await FieldAsync("amount", ConfirmAsync(ctx, flow, 1, attemptId, 0m));
        await FieldAsync("amount", ConfirmAsync(ctx, flow, 1, attemptId, -5m));
        await FieldAsync("amount", ConfirmAsync(ctx, flow, 1, attemptId, amount + 0.5m));
        await FieldAsync("paymentAttemptId", ConfirmAsync(ctx, flow, 1, Guid.Empty, amount));
        await FieldAsync("paymentReference", ConfirmAsync(ctx, flow, 1, attemptId, amount, new string('R', 101)));
        await FieldAsync("note", ConfirmAsync(ctx, flow, 1, attemptId, amount, note: new string('n', 501)));
        // Partial or over-payment: the exact amount due only.
        var mismatch = await ConfirmAsync(ctx, flow, 1, attemptId, amount - 1_000m);
        Assert.Equal(PaymentErrorCodes.CashAmountMismatch, mismatch.ErrorCode);
        Assert.Equal(PaymentErrorCodes.CashAmountMismatch, (await ConfirmAsync(ctx, flow, 1, attemptId, amount + 1_000m)).ErrorCode);
        Assert.Equal(PaymentStatuses.Pending, (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId)).Status);
        Assert.Equal(InstallmentStatuses.Due, (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Status);
    }

    [Fact]
    public async Task CASH03_only_the_assigned_technician_can_confirm_and_staff_have_no_cash_confirmation_path()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var attemptId = await CashChosenAsync(ctx, flow, 1);
        var amount = (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Amount;

        var stranger = await ctx.Scheduling.SeedTechnicianAsync("Stranger", BinhTan);
        Assert.Equal(ContractErrorCodes.NotFound, (await ConfirmAsync(ctx, flow, 1, attemptId, amount, technician: stranger.Id)).ErrorCode);
        // Sales / Manager / Admin: the generic staff confirmation refuses installment cash (no second settlement mechanism).
        var evidence = await ctx.VerifiedFileAsync(flow.Manager.Id, FilePurposes.PaymentEvidence);
        Assert.Equal(PaymentErrorCodes.CashConfirmedByTechnician, (await ctx.PaymentsWithCash().ConfirmCashAttemptAsync(flow.Manager.Id, attemptId,
            new CashConfirmation(amount, Reference(), evidence, null), None)).ErrorCode);
        // The technician's own route cannot settle another payment's money (context of the payment lines).
        var other = await PaymentPlanFlow.AgreedAsync(ctx, "Other customer");
        await PaymentPlanFlow.SignedAsync(ctx, other);
        var otherAttempt = await CashChosenAsync(ctx, other, 1);
        Assert.Equal(CashReceiptErrorCodes.ContextMismatch, (await ConfirmAsync(ctx, flow, 1, otherAttempt, amount)).ErrorCode);
        Assert.Equal(0, await ctx.Db.PaymentAttempts.CountAsync(a => a.Status == PaymentStatuses.Paid));
    }

    [Fact]
    public async Task CASH04_cancelled_superseded_online_or_not_payable_payments_are_refused()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var amount = (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Amount;
        Assert.Equal(PaymentErrorCodes.CashNotSelected, (await ConfirmAsync(ctx, flow, 1, Guid.NewGuid(), amount)).ErrorCode);   // unknown attempt

        // Cancelled cash choice, then a new one: the old attempt is superseded and can never be confirmed.
        var first = await CashChosenAsync(ctx, flow, 1);
        Assert.True((await ctx.InstallmentPayments().CancelAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, None)).Succeeded);
        Assert.Equal(PaymentErrorCodes.CashNotSelected, (await ConfirmAsync(ctx, flow, 1, first, amount)).ErrorCode);
        // An online (PayOS) payment is never confirmed as cash.
        var online = await ctx.InstallmentPayments().StartAsync(InstallmentPayer.Technician, flow.TechnicianId, flow.ContractId, 1, "ONLINE", None);
        Assert.True(online.Succeeded, online.Message);
        Assert.Equal(PaymentErrorCodes.CashNotSelected, (await ConfirmAsync(ctx, flow, 1, online.Value!.Current!.PaymentAttemptId, amount)).ErrorCode);
        Assert.True((await ctx.InstallmentPayments().CancelAsync(InstallmentPayer.Technician, flow.TechnicianId, flow.ContractId, 1, None)).Succeeded);
        var second = await CashChosenAsync(ctx, flow, 1);
        Assert.NotEqual(first, second);
        // The balance has no payment before the customer's acceptance; an unknown installment is 404.
        Assert.Equal(CashReceiptErrorCodes.ContextMismatch, (await ConfirmAsync(ctx, flow, 2, second, amount)).ErrorCode);
        Assert.Equal(PaymentPlanErrorCodes.InstallmentNotFound, (await ConfirmAsync(ctx, flow, 3, second, amount)).ErrorCode);
        Assert.True((await ConfirmAsync(ctx, flow, 1, second, amount)).Succeeded);
        Assert.Equal(1, await ctx.Db.PaymentAttempts.CountAsync(a => a.Status == PaymentStatuses.Paid));
    }

    [Fact]
    public async Task CASH05_a_retried_confirmation_returns_the_same_payment_and_never_settles_twice()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var attemptId = await CashChosenAsync(ctx, flow, 1);
        var amount = (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Amount;
        var reference = Reference();
        Assert.True((await ConfirmAsync(ctx, flow, 1, attemptId, amount, reference)).Succeeded);
        var revision = (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId)).Revision;

        var retry = await ConfirmAsync(ctx, flow, 1, attemptId, amount, reference);   // a mobile retry after a lost response
        Assert.True(retry.Succeeded, retry.ErrorCode + " " + retry.Message);
        Assert.Equal(InstallmentPaymentStates.Paid, retry.Value!.PaymentState);
        Assert.Equal(revision, (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId)).Revision);   // nothing written
        Assert.Single(await ctx.Db.PaymentEvents.AsNoTracking().Where(e => e.PaymentAttemptId == attemptId && e.EventType == "CASH_CONFIRMED").ToListAsync());
        Assert.Single(await ctx.Db.ContractEvents.AsNoTracking().Where(e => e.ContractId == flow.ContractId && e.EventType == "DEPOSIT_PAID").ToListAsync());
        // A different amount on a paid payment is a conflict, never a second collection.
        Assert.Equal(PaymentErrorCodes.AlreadyPaid, (await ConfirmAsync(ctx, flow, 1, attemptId, amount + 1m)).ErrorCode);
    }

    [Fact]
    public async Task CASH06_references_are_unique_and_a_missing_reference_gets_a_generated_one()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx, "First customer");
        var other = await PaymentPlanFlow.AgreedAsync(ctx, "Second customer");
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        await PaymentPlanFlow.SignedAsync(ctx, other);
        var attemptId = await CashChosenAsync(ctx, flow, 1);
        var otherAttempt = await CashChosenAsync(ctx, other, 1);
        var amount = (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Amount;
        var otherAmount = (await PaymentPlanFlow.InstallmentAsync(ctx, other.ContractId, 1)).Amount;

        Assert.True((await ConfirmAsync(ctx, flow, 1, attemptId, amount, reference: null)).Succeeded);
        var attempt = await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId);
        Assert.Equal($"CASH-{attempt.OrderCode}", attempt.ProviderReference);
        var duplicate = await ConfirmAsync(ctx, other, 1, otherAttempt, otherAmount, attempt.ProviderReference);
        Assert.Equal(PaymentErrorCodes.CashReceiptDuplicate, duplicate.ErrorCode);
        Assert.Equal(PaymentStatuses.Pending, (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == otherAttempt)).Status);
        Assert.True((await ConfirmAsync(ctx, other, 1, otherAttempt, otherAmount, Reference())).Succeeded);
    }

    [Fact]
    public async Task CASH07_the_70_percent_balance_in_cash_after_the_acceptance_makes_the_contract_fully_paid()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        var projectId = await PaymentPlanFlow.CompletionReportedAsync(ctx, flow);   // signed in the app, deposit confirmed by the technician
        Assert.Equal(PaymentPlanErrorCodes.InstallmentNotPayable,
            (await ctx.InstallmentPayments().StartAsync(InstallmentPayer.Technician, flow.TechnicianId, flow.ContractId, 2, "CASH", None)).ErrorCode);
        await PaymentPlanFlow.AcceptAsync(ctx, flow, projectId);
        var balance = await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 2);
        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        Assert.Equal(contract.TotalAmount - (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Amount, balance.Amount);   // balance = total − deposit
        Assert.NotNull(balance.DueAt);
        Assert.True(balance.DueAt <= balance.OpenedAt!.Value.AddHours(72));
        var attemptId = await CashChosenAsync(ctx, flow, 2);
        var confirmed = await ConfirmAsync(ctx, flow, 2, attemptId, balance.Amount);
        Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);
        Assert.False(confirmed.Value!.PaidLate);
        var plan = (await PaymentPlanFlow.StaffViewAsync(ctx, flow.ContractId)).PaymentPlan!;
        Assert.Equal((true, 0m, PaymentPlanStages.FullyPaid), (plan.FullyPaid, plan.Outstanding, plan.Stage));
        Assert.Equal(ContractStatuses.Paid, (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Status);
    }

    [Fact]
    public async Task CASH08_a_balance_confirmed_after_its_72_hour_deadline_is_recorded_as_late()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        var projectId = await PaymentPlanFlow.CompletionReportedAsync(ctx, flow);
        await PaymentPlanFlow.AcceptAsync(ctx, flow, projectId);
        var balance = await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 2);
        var attemptId = await CashChosenAsync(ctx, flow, 2);
        ctx.Clock.Now = balance.DueAt!.Value.AddHours(5).ToUniversalTime();
        var confirmed = await ConfirmAsync(ctx, flow, 2, attemptId, balance.Amount);
        Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);
        Assert.True(confirmed.Value!.PaidLate);
        Assert.True((await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 2)).PaidLate);
    }

    [Fact]
    public async Task CASH09_payos_installments_are_unchanged()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var paid = await PaymentPlanFlow.PayOnlineAsync(ctx, flow, 1);
        Assert.Equal(PaymentStatuses.Paid, paid.Status);
        Assert.Equal(InstallmentStatuses.Paid, (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Status);
        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        Assert.Equal(ContractStatuses.Signed, contract.Status);
        Assert.NotNull(contract.DepositPaidAt);
        Assert.Equal(PaymentErrorCodes.CashNotSelected, (await ConfirmAsync(ctx, flow, 1, paid.PaymentAttemptId, paid.Amount)).ErrorCode);   // online money is never "cash"
        // A second online payment cannot be opened for the paid deposit (no duplicate installment settlement).
        Assert.False((await ctx.InstallmentPayments().StartAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, "ONLINE", None)).Succeeded);
    }

    [Fact]
    public async Task CASH10_a_bundled_contract_deposit_in_cash_keeps_the_package_allocation()
    {
        var (w, flow) = await PerPanelServicePackageTests.AgreedBundleAsync(withMaintenance: true);
        await using var _ = w.After;
        var ctx = w.Ctx;
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var attemptId = await CashChosenAsync(ctx, flow, 1);
        var before = (await ctx.InstallmentPayments().GetAsync(InstallmentPayer.Technician, flow.TechnicianId, flow.ContractId, 1, None)).Value!;
        Assert.Equal(before.Amount, before.Allocation!.Installation + before.Allocation.MaintenancePackages + before.Allocation.DisasterPackages);
        var confirmed = await ConfirmAsync(ctx, flow, 1, attemptId, before.Amount);
        Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);
        var view = await PaymentPlanFlow.StaffViewAsync(ctx, flow.ContractId);
        Assert.True(view.PaymentPlan!.DepositPaid);
        Assert.Equal(view.TotalAmount, view.InstallationTotal + view.ServicePackagesTotal);
        Assert.Equal(before.Allocation, confirmed.Value!.Allocation);
    }

    [Fact]
    public async Task CASH11_a_legacy_receipt_still_under_review_is_withdrawn_by_the_direct_confirmation_never_accepted()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var attemptId = await CashChosenAsync(ctx, flow, 1);
        var deposit = await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1);
        // Legacy data from before Business V4: a receipt SUBMITTED for review (it can no longer be reviewed).
        var photo = await ctx.VerifiedFileAsync(flow.TechnicianId, FilePurposes.PaymentEvidence);
        var legacy = new CashReceiptSubmission
        {
            Id = Guid.NewGuid(), PaymentAttemptId = attemptId, Kind = CashReceiptKinds.Installment, ContractId = flow.ContractId, ContractInstallmentId = deposit.Id,
            Amount = deposit.Amount, ReceiptNumber = "PT-LEGACY-1", CollectedByUserId = flow.TechnicianId, CollectedAt = ctx.Clock.GetUtcNow(), EvidenceFileId = photo,
            Status = CashReceiptStatuses.Submitted, SubmittedAt = ctx.Clock.GetUtcNow(), Revision = 1,
        };
        ctx.Db.CashReceiptSubmissions.Add(legacy);
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        Assert.Equal(PaymentStatuses.Pending, (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId)).Status);   // never auto-paid

        Assert.True((await ConfirmAsync(ctx, flow, 1, attemptId, deposit.Amount, Reference())).Succeeded);
        var stored = await ctx.Db.CashReceiptSubmissions.AsNoTracking().SingleAsync(r => r.Id == legacy.Id);
        Assert.Equal((CashReceiptStatuses.Withdrawn, (Guid?)flow.TechnicianId), (stored.Status, stored.ReviewedByUserId));
        Assert.Equal(photo, stored.EvidenceFileId);   // evidence kept as history
        Assert.Equal(1, await ctx.Db.PaymentAttempts.CountAsync(a => a.Status == PaymentStatuses.Paid));
        var types = await ctx.Db.PaymentEvents.AsNoTracking().Where(e => e.PaymentAttemptId == attemptId).Select(e => e.EventType).ToListAsync();
        Assert.Contains("CASH_RECEIPT_WITHDRAWN", types);
        Assert.DoesNotContain("CASH_RECEIPT_ACCEPTED", types);
    }
}
