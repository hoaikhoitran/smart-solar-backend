using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.PaymentPlanFlow;

namespace SmartSolar.Tests.EndToEnd;

/// <summary>
/// E2E Flow 2, Business V4 (2026-12-12): agreement → technician finalizes → customer signs → Manager countersigns (SIGNED, PDF pending from the frozen
/// snapshot) → cash deposit confirmed by the assigned technician → schedule confirmed at once → installation → customer ACCEPT → cash balance confirmed by
/// the technician → FULLY PAID. Money applied exactly once per installment; no receipt, no staff approval; who confirmed and when is recorded.
/// </summary>
public sealed class TechnicianCashConfirmationE2ETests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task E2E_signed_in_the_app_then_cash_deposit_and_cash_balance_confirmed_by_the_assigned_technician()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await AgreedAsync(ctx);
        await SignedAsync(ctx, flow);
        Assert.Equal(PaymentPlanStages.SignedAwaitingDeposit, (await StaffViewAsync(ctx, flow.ContractId)).PaymentPlan!.Stage);

        // Deposit 30 % in cash: the customer chose cash, the technician received and confirmed it.
        var opened = await ctx.InstallmentPayments().StartAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, "CASH", None);
        Assert.True(opened.Succeeded, opened.ErrorCode + " " + opened.Message);
        var deposit = await TechnicianCashConfirmationTests.ConfirmAsync(ctx, flow, 1, opened.Value!.Current!.PaymentAttemptId, opened.Value.Amount, "PT-DEP-01");
        Assert.True(deposit.Succeeded, deposit.ErrorCode + " " + deposit.Message);
        Assert.Equal(PaymentPlanStages.ReadyForInstallation, (await StaffViewAsync(ctx, flow.ContractId)).PaymentPlan!.Stage);

        // Schedule (confirmed at once: the contract is ready), installation, report, customer acceptance.
        var planned = await ctx.Schedules().ProposeAsync(flow.TechnicianId, false, flow.ContractId, InstallationScheduleTests.Plan(note: "Agreed in person"), None);
        Assert.True(planned.Succeeded, planned.ErrorCode + " " + planned.Message);
        Assert.Equal(InstallationScheduleStatuses.Confirmed, planned.Value!.Status);
        var projectId = planned.Value.ProjectId!.Value;
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);
        Assert.True((await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None, SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests.SafeSite)).Succeeded);
        await InstallationTests.AddCompletionEvidenceAsync(ctx, projectId, flow.TechnicianId);
        Assert.True((await InstallationTests.RegisterPanelAndInverterAsync(ctx, projectId, flow.TechnicianId)).Succeeded);
        Assert.True((await ctx.Installations().ReportCompletionAsync(flow.TechnicianId, projectId, "Done", null, None)).Succeeded);
        await AcceptAsync(ctx, flow, projectId);

        // Balance 70 % in cash.
        var balanceAttempt = await TechnicianCashConfirmationTests.CashChosenAsync(ctx, flow, 2);
        Assert.Equal(ContractStatuses.Signed, (await StaffViewAsync(ctx, flow.ContractId)).Status);   // choosing cash is not paying
        var balanceAmount = (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 2)).Amount;
        Assert.True((await TechnicianCashConfirmationTests.ConfirmAsync(ctx, flow, 2, balanceAttempt, balanceAmount, "PT-BAL-01")).Succeeded);

        var view = await StaffViewAsync(ctx, flow.ContractId);
        Assert.Equal((ContractStatuses.Paid, PaymentPlanStages.FullyPaid, 0m), (view.Status, view.PaymentPlan!.Stage, view.PaymentPlan.Outstanding));
        Assert.Equal(view.TotalAmount, view.PaymentPlan.Paid);
        Assert.Equal(InstallationStatuses.Completed, (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync()).Status);
        var paid = await ctx.Db.PaymentAttempts.AsNoTracking().Where(a => a.Status == PaymentStatuses.Paid).ToListAsync();
        Assert.Equal(2, paid.Count);
        Assert.All(paid, a => Assert.Equal((flow.TechnicianId, (Guid?)null), (a.ConfirmedByUserId!.Value, a.EvidenceFileId)));
        Assert.Equal(["PT-BAL-01", "PT-DEP-01"], paid.Select(a => a.ProviderReference!).Order());
        Assert.Equal(view.TotalAmount, await ctx.Db.PaymentAttemptItems.Where(i => i.Status == PaymentItemStatuses.Settled).SumAsync(i => i.Amount));
        Assert.Equal(0, await ctx.Db.CashReceiptSubmissions.CountAsync());
        // The finalized signed document comes from the frozen snapshot with both signatures.
        var final = await ctx.Db.ContractFinalDocuments.AsNoTracking().SingleAsync(d => d.ContractId == flow.ContractId);
        Assert.Equal((await ctx.Db.ContractSigningSnapshots.AsNoTracking().SingleAsync(s => s.ContractId == flow.ContractId)).ContentSha256, final.DocumentHash);
    }

    [Fact]
    public async Task E2E_signed_in_the_app_then_payos_deposit_installation_acceptance_and_payos_balance_fully_paid()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await AgreedAsync(ctx);
        // Deposit QR before the signatures: refused.
        Assert.Equal(PaymentPlanErrorCodes.InstallmentNotPayable,
            (await ctx.InstallmentPayments().StartAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, "ONLINE", None)).ErrorCode);
        var projectId = await CompletionReportedAsync(ctx, flow, payOnline: true);   // signed in the app, QR deposit by the verified webhook, schedule, installation
        Assert.Equal(ContractStatuses.Signed, (await StaffViewAsync(ctx, flow.ContractId)).Status);   // installed with 30 % only
        await AcceptAsync(ctx, flow, projectId);
        var balance = await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 2);
        Assert.True(balance.DueAt <= balance.OpenedAt!.Value.AddHours(72));
        await PayOnlineAsync(ctx, flow, 2, InstallmentPayer.Customer, "FT-BALANCE");
        var view = await StaffViewAsync(ctx, flow.ContractId);
        Assert.Equal((ContractStatuses.Paid, PaymentPlanStages.FullyPaid, 0m), (view.Status, view.PaymentPlan!.Stage, view.PaymentPlan.Outstanding));
        Assert.Equal(new[] { ContractStatuses.Signed, ContractStatuses.Paid }, view.Events!.Where(e => e.EventType == "STATUS_CHANGED").Select(e => e.ToStatus));
        Assert.Equal(view.TotalAmount, await ctx.Db.PaymentAttemptItems.Where(i => i.Status == PaymentItemStatuses.Settled).SumAsync(i => i.Amount));
        Assert.Equal(2, await ctx.Db.PaymentAttempts.CountAsync(a => a.Status == PaymentStatuses.Paid && a.Provider != PaymentProviders.Cash));
    }

    [Fact]
    public async Task E2E_manager_rejection_correction_and_re_signing_then_deposit_and_installable()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await AgreedAsync(ctx);
        await ContractSigningFlow.PrepareAsync(ctx, flow.ContractId, flow.Manager.Id);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        var rejected = await ctx.ContractSigning().RejectAsync(flow.Manager.Id, flow.ContractId, "Thiếu thông tin người đại diện", null, None);
        Assert.True(rejected.Succeeded, rejected.ErrorCode + " " + rejected.Message);
        // Correction by the technician, finalized again, both sign again.
        var revision = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Revision;
        Assert.True((await ctx.ContractReviews().SupplementAsync(flow.TechnicianId, flow.ContractId, revision,
            System.Text.Json.JsonDocument.Parse("""{"representativeName":"Trần Văn B"}""").RootElement, None)).Succeeded);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        Assert.True((await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId)).Succeeded);
        var snapshots = await ctx.Db.ContractSigningSnapshots.AsNoTracking().Where(x => x.ContractId == flow.ContractId).OrderBy(x => x.SigningSession).ToListAsync();
        Assert.Equal(2, snapshots.Count);
        Assert.NotEqual(snapshots[0].ContentSha256, snapshots[1].ContentSha256);   // the corrected content is a new version; the old one is kept
        var final = await ctx.Db.ContractFinalDocuments.AsNoTracking().SingleAsync(d => d.ContractId == flow.ContractId);
        Assert.Equal((snapshots[1].ContentSha256, 2), (final.DocumentHash, final.SigningSession));   // the PDF is the re-signed version
        await PayCashAsync(ctx, flow, 1, InstallmentPayer.Customer);
        Assert.True(ContractStatuses.IsReadyForInstallation(await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)));
    }
}
