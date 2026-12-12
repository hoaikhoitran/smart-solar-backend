using System.Reflection;
using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.OnSiteSurveys;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Simplified installation workflow and no refunds (2026-12-12), production handlers on SQLite:
/// <list type="bullet">
/// <item>the technician's survey carries the full technical assessment (structure, connection, fire safety, construction safety, legal documents) and the
/// confirmation of a conditional conclusion;</item>
/// <item>no Manager readiness approval: the technician of the accepted assignment starts once the contract is signed, the deposit verified, the survey
/// valid, the required legal documents recorded and the site confirmed safe;</item>
/// <item>SmartSolar never refunds: money received but not applied is recorded, nothing else.</item>
/// </list>
/// </summary>
public sealed class SimplifiedInstallationAndNoRefundTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task SetSurveyAsync(InstallationWorkflowTestContext ctx, Guid surveyRequestId, Action<OnSiteSurveyReport> change)
    {
        foreach (var report in await ctx.Db.OnSiteSurveyReports.Where(r => r.SurveyRequestId == surveyRequestId).ToListAsync()) change(report);
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
    }

    private static async Task<Guid> SurveyRequestOfAsync(InstallationWorkflowTestContext ctx, Guid contractId)
        => (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId)).SurveyRequestId;

    /// <summary>A 30/70 contract signed in the app with its deposit paid in cash, the schedule agreed: a SCHEDULED project with the accepted technician.</summary>
    private static async Task<(PaymentPlanFlow.Agreed Flow, Guid ProjectId)> ScheduledAsync(InstallationWorkflowTestContext ctx)
    {
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.PayCashAsync(ctx, flow, 1);   // signs in the app first (customer, then the Manager's countersignature)
        var planned = await ctx.Schedules().ProposeAsync(flow.TechnicianId, false, flow.ContractId, InstallationScheduleTests.Plan(note: "Agreed in person"), None);
        Assert.True(planned.Succeeded, planned.ErrorCode + " " + planned.Message);
        return (flow, planned.Value!.ProjectId!.Value);
    }

    // ---------------------------------------------------------------- survey and contract (scenarios 1, 2)

    [Fact]
    public void S01_a_survey_needs_its_three_criteria_and_the_conclusion_is_derived_from_them()
    {
        var complete = OnSiteSurveyTests.FullData();
        Assert.Null(OnSiteSurveyHandlers.Validate(complete, forCompletion: true));
        var missing = OnSiteSurveyHandlers.Validate(complete with { StructuralSuitability = null, ElectricalSuitability = null, FireSafetySuitability = null },
            forCompletion: true)!;
        Assert.Equal(new[] { "electricalSuitability", "fireSafetySuitability", "structuralSuitability" }, missing.Keys.Order());
        // Only SUITABLE / NOT_SUITABLE; no conditional value; a conclusion that contradicts the criteria is refused.
        Assert.Contains("fireSafetySuitability", OnSiteSurveyHandlers.Validate(complete with { FireSafetySuitability = "SUITABLE_WITH_CONDITIONS" }, forCompletion: false)!.Keys);
        Assert.Contains("installationFeasibility", OnSiteSurveyHandlers.Validate(complete with { InstallationFeasibility = "FEASIBLE_WITH_CONDITIONS" }, forCompletion: false)!.Keys);
        Assert.Contains("installationFeasibility", OnSiteSurveyHandlers.Validate(complete with { ElectricalSuitability = "NOT_SUITABLE" }, forCompletion: false)!.Keys);
        // One criterion not met: NOT_FEASIBLE with a mandatory reason.
        var notMet = complete with { ElectricalSuitability = "NOT_SUITABLE", InstallationFeasibility = null };
        Assert.Contains("feasibilityReasons", OnSiteSurveyHandlers.Validate(notMet, forCompletion: true)!.Keys);
        Assert.Null(OnSiteSurveyHandlers.Validate(notMet with { FeasibilityReasons = "Cabinet too small" }, forCompletion: true));
        Assert.Equal("NOT_FEASIBLE", OnSiteSurveyVocabulary.DeriveFeasibility("SUITABLE", "SUITABLE", "NOT_SUITABLE"));
        Assert.Equal("FEASIBLE", OnSiteSurveyVocabulary.DeriveFeasibility("SUITABLE", "SUITABLE", "SUITABLE"));
        Assert.Null(OnSiteSurveyVocabulary.DeriveFeasibility("SUITABLE", null, "SUITABLE"));
    }

    [Fact]
    public async Task S02_a_survey_that_is_not_feasible_blocks_the_contract_and_an_older_conditional_one_is_not_treated_as_feasible()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await ContractSigningFlow.PrepareAsync(ctx, flow.ContractId, flow.Manager.Id);
        var requestId = await SurveyRequestOfAsync(ctx, flow.ContractId);
        var revision = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Revision;

        await SetSurveyAsync(ctx, requestId, r => { r.StructuralSuitability = "NOT_SUITABLE"; r.InstallationFeasibility = "NOT_FEASIBLE"; r.FeasibilityReasons = "Roof cannot carry the load"; });
        Assert.Equal(ContractErrorCodes.SurveyNotFeasible, (await ctx.ContractReviews().SubmitAsync(flow.TechnicianId, flow.ContractId, revision, None)).ErrorCode);

        // Stored by an earlier version: never converted to FEASIBLE.
        await SetSurveyAsync(ctx, requestId, r => { r.StructuralSuitability = "SUITABLE_WITH_CONDITIONS"; r.InstallationFeasibility = "FEASIBLE_WITH_CONDITIONS"; });
        Assert.Equal(ContractErrorCodes.SurveyNotFeasible, (await ctx.ContractReviews().SubmitAsync(flow.TechnicianId, flow.ContractId, revision, None)).ErrorCode);

        await SetSurveyAsync(ctx, requestId, r => { r.StructuralSuitability = "SUITABLE"; r.InstallationFeasibility = "FEASIBLE"; });
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
    }

    // ---------------------------------------------------------------- start (scenarios 5–9, 18)

    [Fact]
    public async Task S06_a_ready_project_starts_with_one_tap_without_checklist_safety_confirmation_or_manager_approval()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, projectId) = await ScheduledAsync(ctx);
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);

        var project = await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId);
        Assert.Null(project.ReadinessStatus);
        Assert.Empty(await ctx.Db.InstallationChecklistItems.AsNoTracking().Where(i => i.ProjectId == projectId).ToListAsync());
        var view = (await ctx.Installations().GetForTechnicianAsync(flow.TechnicianId, projectId, None)).Value!;
        Assert.Equal((true, (string?)null), (view.CanStart, view.StartBlockedReason));
        Assert.Equal((true, true, (string?)null), (view.StartConditions!.ContractReady, view.StartConditions.SurveyFeasible, view.StartConditions.BlockedReason));

        var started = await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None);
        Assert.True(started.Succeeded, started.ErrorCode + " " + started.Message);
        Assert.Equal(InstallationStatuses.InProgress, started.Value!.Status);
        Assert.Null((await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).SafetyCheckStatus);   // never written
        var events = await ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.ProjectId == projectId).Select(e => e.EventType).ToListAsync();
        Assert.DoesNotContain(events, e => e.StartsWith("READINESS_", StringComparison.Ordinal) || e.StartsWith("SITE_SAFETY", StringComparison.Ordinal));
        // Idempotent: a repeated start changes nothing.
        Assert.Equal(started.Value.Revision, (await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None)).Value!.Revision);
    }

    [Fact]
    public async Task S07_only_the_technician_of_the_accepted_assignment_can_start()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, projectId) = await ScheduledAsync(ctx);
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);
        var other = await ctx.Scheduling.SeedTechnicianAsync("Not assigned", SchedulingTestContext.BinhTan);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await ctx.Installations().StartProjectAsync(other.Id, projectId, None)).ErrorCode);
        Assert.Equal(InstallationStatuses.Scheduled, (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Status);
    }

    [Fact]
    public async Task S05_S08_the_start_rechecks_the_contract_and_the_survey_not_only_the_screen()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, projectId) = await ScheduledAsync(ctx);
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);
        var requestId = await SurveyRequestOfAsync(ctx, flow.ContractId);
        // The survey no longer supports the installation (fire safety NOT_SUITABLE): refused.
        await SetSurveyAsync(ctx, requestId, r => { r.FireSafetySuitability = "NOT_SUITABLE"; r.InstallationFeasibility = "NOT_FEASIBLE"; r.FeasibilityReasons = "No fire separation"; });
        Assert.Equal(InstallationErrorCodes.SurveyNotValid, (await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None)).ErrorCode);
        // An older conditional conclusion is not FEASIBLE either.
        await SetSurveyAsync(ctx, requestId, r => { r.FireSafetySuitability = "SUITABLE_WITH_CONDITIONS"; r.InstallationFeasibility = "FEASIBLE_WITH_CONDITIONS"; });
        Assert.Equal(InstallationErrorCodes.SurveyNotValid, (await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None)).ErrorCode);
        await SetSurveyAsync(ctx, requestId, r => { r.FireSafetySuitability = "SUITABLE"; r.InstallationFeasibility = "FEASIBLE"; });
        // Deposit not verified (as for a contract signed but not paid): refused, whatever the screen shows.
        var contract = await ctx.Db.CustomerContracts.SingleAsync(c => c.Id == flow.ContractId);
        contract.DepositPaidAt = null;   // readiness needs the verified deposit time
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        Assert.Equal(InstallationErrorCodes.ContractNotPaid, (await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None)).ErrorCode);
        Assert.Equal(InstallationStatuses.Scheduled, (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Status);
    }

    [Fact]
    public async Task S18_a_project_left_with_an_old_readiness_decision_checklist_or_safety_issue_is_not_stuck()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, projectId) = await ScheduledAsync(ctx);
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);
        // As stored by earlier versions: a REJECTED readiness decision, checklist rows still PENDING and required.
        var old = await ctx.Db.InstallationProjects.SingleAsync(p => p.Id == projectId);
        (old.ReadinessStatus, old.ReadinessReason, old.ReadinessDecidedByUserId, old.ReadinessDecidedAt) =
            (ReadinessStatuses.Rejected, "old decision", flow.Manager.Id, DateTimeOffset.UtcNow);
        foreach (var code in new[] { "GRID_CONNECTION_APPROVAL", "FIRE_SAFETY_APPROVAL", "INSTALLATION_CONFIGURATION_VERIFIED" })
            ctx.Db.InstallationChecklistItems.Add(new InstallationChecklistItem { Id = Guid.NewGuid(), ProjectId = projectId, Code = code, Title = code, IsRequired = true,
                Status = ChecklistStatuses.Pending });
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var started = await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None);
        Assert.True(started.Succeeded, started.ErrorCode + " " + started.Message);
        Assert.Equal(ReadinessStatuses.Rejected, (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).ReadinessStatus);   // history kept
    }

    // ---------------------------------------------------------------- payments (scenarios 3, 4, 10, 11)

    [Fact]
    public async Task S03_S04_S10_S11_deposit_after_both_signatures_balance_after_acceptance_and_an_unpaid_attempt_can_be_cancelled()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        var payments = ctx.InstallmentPayments();
        Assert.Equal(PaymentPlanErrorCodes.InstallmentNotPayable, (await payments.StartAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, "CASH", None)).ErrorCode);
        await ContractSigningFlow.PrepareAsync(ctx, flow.ContractId, flow.Manager.Id);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        // Customer signed, Manager not yet: still not payable.
        Assert.Equal(PaymentPlanErrorCodes.InstallmentNotPayable, (await payments.StartAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, "CASH", None)).ErrorCode);
        Assert.True((await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId)).Succeeded);
        // Balance before the acceptance: not payable.
        Assert.Equal(PaymentPlanErrorCodes.InstallmentNotPayable, (await payments.StartAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 2, "CASH", None)).ErrorCode);
        // An unpaid deposit attempt is cancelled (not a refund) and opened again.
        var opened = await payments.StartAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, "ONLINE", None);
        Assert.True(opened.Succeeded, opened.ErrorCode + " " + opened.Message);
        var cancelled = await payments.CancelAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, None);
        Assert.True(cancelled.Succeeded, cancelled.ErrorCode + " " + cancelled.Message);
        Assert.Equal(PaymentStatuses.Cancelled, (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == opened.Value!.Current!.PaymentAttemptId)).Status);
        Assert.True((await payments.StartAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, "ONLINE", None)).Succeeded);
        Assert.Equal(0, await ctx.Db.UnappliedPayments.CountAsync() + await ctx.Db.RefundRecords.CountAsync());
    }

    // ---------------------------------------------------------------- no refund (scenarios 12, 13, 15, 17)

    [Fact]
    public async Task S13_cancelling_a_project_never_refunds_and_leaves_paid_money_untouched()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, projectId) = await ScheduledAsync(ctx);
        var paidBefore = await ctx.Db.PaymentAttempts.AsNoTracking().Where(a => a.Status == PaymentStatuses.Paid).Select(a => new { a.Id, a.Amount, a.PaidAt }).ToListAsync();
        Assert.NotEmpty(paidBefore);
        var project = (await ctx.Installations().GetForManagerAsync(projectId, None)).Value!;
        var cancelled = await ctx.Installations().CancelAsync(flow.Manager.Id, projectId, project.Revision, "Customer moved house", None);
        Assert.True(cancelled.Succeeded, cancelled.ErrorCode + " " + cancelled.Message);
        Assert.Equal(paidBefore.Select(p => (p.Id, p.Amount, p.PaidAt)),
            (await ctx.Db.PaymentAttempts.AsNoTracking().Where(a => a.Status == PaymentStatuses.Paid).Select(a => new { a.Id, a.Amount, a.PaidAt }).ToListAsync())
            .Select(p => (p.Id, p.Amount, p.PaidAt)));
        Assert.Equal(InstallmentStatuses.Paid, (await ctx.Db.ContractInstallments.AsNoTracking().SingleAsync(i => i.ContractId == flow.ContractId && i.Sequence == 1)).Status);
        Assert.Equal(0, await ctx.Db.UnappliedPayments.CountAsync() + await ctx.Db.RefundRecords.CountAsync());
        Assert.DoesNotContain(await ctx.Db.AfterSalesNotifications.AsNoTracking().Select(n => n.Type).ToListAsync(), t => t.Contains("REFUND", StringComparison.Ordinal));
    }

    [Fact]
    public async Task S12_discarding_a_contract_never_refunds()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var ready = await ContractTests.AcceptedQuotationAsync(ctx, "Withdrawing customer");
        var draft = await ContractTests.DraftAsync(ctx, ready, "Terms");
        Assert.True((await ctx.Contracts().DiscardAsync(ready.Survey.Sales.Id, draft.ContractId, draft.Revision, "Customer withdrew", None)).Succeeded);
        Assert.Equal(ContractStatuses.Discarded, (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == draft.ContractId)).Status);
        Assert.Equal(0, await ctx.Db.UnappliedPayments.CountAsync() + await ctx.Db.RefundRecords.CountAsync());
    }

    [Fact]
    public void S15_no_component_executes_refunds_any_more()
    {
        // Every type whose name mentions a refund is either the history mapping of refund_record or the retired (410) route.
        var allowed = new HashSet<string>
        {
            nameof(RefundRecord), nameof(RefundStatuses), "RefundRecordConfiguration", "AfterSalesRefundsController",
        };
        var assemblies = new[] { typeof(RefundRecord).Assembly, typeof(SmartSolar.Api.Controllers.OperationResultControllerBase).Assembly,
            typeof(SmartSolar.Infrastructure.Persistence.AppDbContext).Assembly };
        var refundTypes = assemblies.SelectMany(a => a.GetTypes()).Where(t => t.Namespace?.Contains("Migrations", StringComparison.Ordinal) != true)
            .Where(t => t.Name.Contains("Refund", StringComparison.OrdinalIgnoreCase) && !t.Name.Contains('<')).Select(t => t.Name).Distinct().ToList();
        Assert.All(refundTypes, name => Assert.Contains(name, allowed));
        // No background worker, consumer or hosted service handles refunds; the retired controller only answers 410.
        Assert.DoesNotContain(assemblies.SelectMany(a => a.GetTypes()), t => typeof(Microsoft.Extensions.Hosting.IHostedService).IsAssignableFrom(t)
                                                                           && t.Name.Contains("Refund", StringComparison.OrdinalIgnoreCase));
        var retired = typeof(SmartSolar.Api.Controllers.AfterSalesRefundsController);
        Assert.Empty(retired.GetConstructors().SelectMany(c => c.GetParameters()));
        Assert.All(retired.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly), m => Assert.Equal(typeof(Microsoft.AspNetCore.Mvc.IActionResult), m.ReturnType));
        // The duplicate-payment state is never written: the constant only names the stored history.
        Assert.Equal("REFUND_REQUIRED", PaymentStatuses.LegacyRefundRequired);
        Assert.DoesNotContain(FinancialResolutionStatuses.UnresolvedPaidRepair, new[] { "REFUND_PENDING", "REFUNDED" });
    }
}
