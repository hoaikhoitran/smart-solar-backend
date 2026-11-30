using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;

namespace SmartSolar.Tests.Integration.InstallationWorkflow;

/// <summary>
/// PAY-04 on a disposable PostgreSQL database (2026-11-29): concurrent Sales / Sales / Admin reviews and concurrent Sales direct confirmations settle
/// the money exactly once, with the winner recorded as the actor. The service guards and row locks are unchanged; only the actors are Sales / Admin.
/// </summary>
[Collection(WallClockSensitiveCollection.Name)]
public sealed class PostgresSalesPaymentDeskTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [PostgresFact]
    public async Task Concurrent_sales_accepts_and_an_admin_reject_settle_the_deposit_at_most_once()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        var salesA = (await ctx.Scheduling.Inner.SeedUserAsync("Sales A")).Id;
        var salesB = (await ctx.Scheduling.Inner.SeedUserAsync("Sales B")).Id;
        var admin = (await ctx.Scheduling.Inner.SeedUserAsync("Admin")).Id;
        var attemptId = await TechnicianCashReceiptTests.CashChosenAsync(ctx, flow, 1);
        var receipt = await TechnicianCashReceiptTests.SentAsync(ctx, flow, 1, attemptId, "PT-PG-SALES");

        var calls = new[] { salesA, salesB }.Select(actor => Task.Run(async () =>
        {
            await using var db = database.NewContext();
            var r = await ctx.PaymentsWithCash(db).AcceptCashReceiptAsync(actor, receipt.CashReceiptId, receipt.Revision, null, None);
            return (r.Succeeded, Actor: actor);
        })).Append(Task.Run(async () =>
        {
            await using var db = database.NewContext();
            var r = await ctx.PaymentsWithCash(db).RejectCashReceiptAsync(admin, receipt.CashReceiptId, receipt.Revision, "race", None);
            return (r.Succeeded, Actor: admin);
        }));
        var outcomes = await Task.WhenAll(calls);
        var winner = Assert.Single(outcomes, o => o.Succeeded);

        await using var check = database.NewContext();
        var stored = await check.CashReceiptSubmissions.AsNoTracking().SingleAsync();
        var attempt = await check.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId);
        var installment = await check.ContractInstallments.AsNoTracking().SingleAsync(i => i.ContractId == flow.ContractId && i.Sequence == 1);
        Assert.Equal(winner.Actor, stored.ReviewedByUserId);
        if (stored.Status == CashReceiptStatuses.Accepted)
        {
            Assert.Equal((PaymentStatuses.Paid, (Guid?)winner.Actor, InstallmentStatuses.Paid), (attempt.Status, attempt.ConfirmedByUserId, installment.Status));
            Assert.Equal(1, await check.PaymentAttemptItems.CountAsync(i => i.PaymentAttemptId == attemptId && i.Status == PaymentItemStatuses.Settled));
            Assert.Equal(1, await check.PaymentEvents.CountAsync(e => e.PaymentAttemptId == attemptId && e.EventType == "CASH_CONFIRMED"));
        }
        else
        {
            Assert.Equal((CashReceiptStatuses.Rejected, admin), (stored.Status, winner.Actor));
            Assert.Equal((PaymentStatuses.Pending, (Guid?)null, InstallmentStatuses.Due), (attempt.Status, attempt.ConfirmedByUserId, installment.Status));
        }
    }

    [PostgresFact]
    public async Task Two_sales_users_confirming_the_same_cash_attempt_at_once_record_one_payment()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        var attemptId = await TechnicianCashReceiptTests.CashChosenAsync(ctx, flow, 1);
        var amount = (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Amount;
        var actors = new List<(Guid Id, Guid Evidence, string Reference)>();
        for (var i = 0; i < 3; i++)
        {
            var id = (await ctx.Scheduling.Inner.SeedUserAsync($"Sales {i}")).Id;
            actors.Add((id, await ctx.VerifiedFileAsync(id, FilePurposes.PaymentEvidence), $"PT-PG-DC-{i}"));
        }
        var results = await Task.WhenAll(actors.Select(a => Task.Run(async () =>
        {
            await using var db = database.NewContext();
            var r = await ctx.PaymentsWithCash(db).ConfirmCashAttemptAsync(a.Id, attemptId, new CashConfirmation(amount, a.Reference, a.Evidence, null), None);
            return (r.Succeeded, r.ErrorCode, a.Id);
        })));
        var winner = Assert.Single(results, r => r.Succeeded);
        Assert.All(results.Where(r => !r.Succeeded), r => Assert.Contains(r.ErrorCode, new[] { PaymentErrorCodes.AlreadyPaid, PaymentErrorCodes.CashNotSelected }));
        await using var check = database.NewContext();
        var attempt = await check.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId);
        Assert.Equal((PaymentStatuses.Paid, (Guid?)winner.Id, amount), (attempt.Status, attempt.ConfirmedByUserId, attempt.AmountPaid!.Value));
        Assert.Equal(1, await check.PaymentAttemptItems.CountAsync(i => i.PaymentAttemptId == attemptId && i.Status == PaymentItemStatuses.Settled));
        Assert.Equal(InstallmentStatuses.Paid, (await check.ContractInstallments.AsNoTracking().SingleAsync(i => i.ContractId == flow.ContractId && i.Sequence == 1)).Status);
    }
}
