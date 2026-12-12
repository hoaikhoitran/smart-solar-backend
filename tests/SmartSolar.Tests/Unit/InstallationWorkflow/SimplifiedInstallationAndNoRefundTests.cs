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
    private static async Task<(PaymentPlanFlow.Agreed Flow, Guid ProjectId)> ScheduledAsync(InstallationWorkflowTestContext ctx, string? permits = null)
    {
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        if (permits is not null) await SetSurveyAsync(ctx, await SurveyRequestOfAsync(ctx, flow.ContractId), r => r.RequiredPermits = permits);
        await PaymentPlanFlow.PayCashAsync(ctx, flow, 1);   // signs in the app first (customer, then the Manager's countersignature)
        var planned = await ctx.Schedules().ProposeAsync(flow.TechnicianId, false, flow.ContractId, InstallationScheduleTests.Plan(note: "Agreed in person"), None);
        Assert.True(planned.Succeeded, planned.ErrorCode + " " + planned.Message);
        return (flow, planned.Value!.ProjectId!.Value);
    }

    // ---------------------------------------------------------------- survey and contract (scenarios 1, 2)

    [Fact]
    public void S01_a_survey_without_the_full_technical_assessment_cannot_be_completed_and_conclusions_stay_consistent()
    {
        var complete = OnSiteSurveyTests.FullData();
        Assert.Null(OnSiteSurveyHandlers.Validate(complete, forCompletion: true));
        var missing = OnSiteSurveyHandlers.Validate(complete with
        {
            StructuralSuitability = null, ElectricalSuitability = null, FireSafetySuitability = null, SafetyRequirements = null, ProposedInverterLocation = null,
            RequiredPermits = null,
        }, forCompletion: true)!;
        Assert.Equal(new[] { "electricalSuitability", "fireSafetySuitability", "proposedInverterLocation", "requiredPermits", "safetyRequirements", "structuralSuitability" },
            missing.Keys.Where(k => k is not ("feasibilityReasons")).Order());
        // An empty permit list is an assessment ("no legal document needed"); an unknown code is not.
        Assert.Null(OnSiteSurveyHandlers.Validate(complete with { RequiredPermits = [] }, forCompletion: true));
        Assert.Contains("requiredPermits", OnSiteSurveyHandlers.Validate(complete with { RequiredPermits = ["BUILDING_PERMIT"] }, forCompletion: false)!.Keys);
        // A conditional or unsuitable assessment is never concluded FEASIBLE; a conditional conclusion states its reasons.
        Assert.Contains("installationFeasibility", OnSiteSurveyHandlers.Validate(complete with { FireSafetySuitability = "SUITABLE_WITH_CONDITIONS" }, forCompletion: true)!.Keys);
        Assert.Contains("installationFeasibility", OnSiteSurveyHandlers.Validate(complete with { FireSafetySuitability = "NOT_SUITABLE" }, forCompletion: true)!.Keys);
        Assert.Contains("feasibilityReasons", OnSiteSurveyHandlers.Validate(complete with { InstallationFeasibility = "FEASIBLE_WITH_CONDITIONS" }, forCompletion: true)!.Keys);
        Assert.Null(OnSiteSurveyHandlers.Validate(complete with
        {
            InstallationFeasibility = "FEASIBLE_WITH_CONDITIONS", FireSafetySuitability = "SUITABLE_WITH_CONDITIONS", FeasibilityReasons = "Fire separation wall before mounting",
        }, forCompletion: true));
    }

    [Fact]
    public async Task S02_a_not_feasible_survey_blocks_the_contract_and_a_conditional_one_needs_the_technicians_confirmation_for_its_current_version()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await ContractSigningFlow.PrepareAsync(ctx, flow.ContractId, flow.Manager.Id);
        var requestId = await SurveyRequestOfAsync(ctx, flow.ContractId);
        var revision = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Revision;

        await SetSurveyAsync(ctx, requestId, r => { r.InstallationFeasibility = "NOT_FEASIBLE"; r.FeasibilityReasons = "Roof cannot carry the load"; });
        Assert.Equal(ContractErrorCodes.SurveyNotFeasible, (await ctx.ContractReviews().SubmitAsync(flow.TechnicianId, flow.ContractId, revision, None)).ErrorCode);

        await SetSurveyAsync(ctx, requestId, r => { r.InstallationFeasibility = "FEASIBLE_WITH_CONDITIONS"; r.FeasibilityReasons = "Replace the main breaker first"; });
        var unconfirmed = await ctx.ContractReviews().SubmitAsync(flow.TechnicianId, flow.ContractId, revision, None);
        Assert.Equal(ContractErrorCodes.SurveyConditionsNotConfirmed, unconfirmed.ErrorCode);
        Assert.Equal(409, SmartSolar.Api.Controllers.OperationResultControllerBase.StatusFor(unconfirmed.ErrorCode!));

        // Only the survey technician confirms, with a note, for the current version; it is recorded and idempotent.
        var report = await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == requestId);
        Assert.Equal("VALIDATION_FAILED", (await ctx.OnSite().ConfirmConditionsAsync(new(report.TechnicianUserId, report.AppointmentId, report.Revision, " "), None)).ErrorCode);
        var confirmed = await ctx.OnSite().ConfirmConditionsAsync(new(report.TechnicianUserId, report.AppointmentId, report.Revision, "Breaker replaced, photo in the file"), None);
        Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);
        Assert.Equal((true, true, report.Version), (confirmed.Value!.Conditions!.HasConditions, confirmed.Value.Conditions.Confirmed, confirmed.Value.Conditions.ConfirmedVersion!.Value));
        var again = await ctx.OnSite().ConfirmConditionsAsync(new(report.TechnicianUserId, report.AppointmentId, 0, "again"), None);
        Assert.Equal(confirmed.Value.Revision, again.Value!.Revision);   // unchanged
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);

        // The confirmation belongs to that version: a later version (an amendment) needs a new one, and the contract is not signable meanwhile.
        await SetSurveyAsync(ctx, requestId, r => r.Version++);
        var package = (await ctx.ContractSigning().CustomerPackageAsync(flow.CustomerId, flow.ContractId, None)).Value!;
        Assert.Contains("SURVEY_CONDITIONS_NOT_CONFIRMED", package.Blockers);
    }

    // ---------------------------------------------------------------- start (scenarios 5–9, 18)

    [Fact]
    public async Task S06_a_ready_project_starts_without_any_manager_readiness_approval_once_the_technician_confirms_the_site()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, projectId) = await ScheduledAsync(ctx);
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);   // the legal documents the survey requires

        var project = await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId);
        Assert.Null(project.ReadinessStatus);
        Assert.DoesNotContain(await ctx.Db.InstallationChecklistItems.AsNoTracking().Where(i => i.ProjectId == projectId).Select(i => i.Code).ToListAsync(),
            DefaultInstallationPlan.RetiredReadinessCodes.Contains);
        var view = (await ctx.Installations().GetForTechnicianAsync(flow.TechnicianId, projectId, None)).Value!;
        Assert.Equal((false, InstallationErrorCodes.SiteSafetyNotConfirmed), (view.CanStart, view.StartBlockedReason));
        Assert.Equal((true, true, true, 0), (view.StartConditions!.ContractReady, view.StartConditions.SurveyValid, view.StartConditions.SurveyConditionsConfirmed,
            view.StartConditions.MissingDocuments.Count));

        var started = await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None, InstallationTests.SafeSite);
        Assert.True(started.Succeeded, started.ErrorCode + " " + started.Message);
        Assert.Equal(InstallationStatuses.InProgress, started.Value!.Status);
        project = await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId);
        Assert.Equal((SiteSafetyCheckStatuses.Confirmed, flow.TechnicianId), (project.SafetyCheckStatus, project.SafetyCheckedByUserId!.Value));
        var events = await ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.ProjectId == projectId).Select(e => e.EventType).ToListAsync();
        Assert.Contains(InstallationEventTypes.SiteSafetyConfirmed, events);
        Assert.DoesNotContain(events, e => e.StartsWith("READINESS_", StringComparison.Ordinal));
        // Idempotent: a repeated start changes nothing.
        Assert.Equal(started.Value.Revision, (await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None, InstallationTests.SafeSite)).Value!.Revision);
    }

    [Fact]
    public async Task S07_only_the_technician_of_the_accepted_assignment_can_start_or_check_the_site()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, projectId) = await ScheduledAsync(ctx);
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);
        var other = await ctx.Scheduling.SeedTechnicianAsync("Not assigned", SchedulingTestContext.BinhTan);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await ctx.Installations().StartProjectAsync(other.Id, projectId, None, InstallationTests.SafeSite)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound,
            (await ctx.Installations().RecordSafetyCheckAsync(other.Id, projectId, new SiteSafetyCheckInput(true, true, null), None)).ErrorCode);
        // The assigned technician without a confirmation is refused too; a confirmation can only name an existing assignment (foreign key).
        Assert.Equal(InstallationErrorCodes.SiteSafetyNotConfirmed, (await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None)).ErrorCode);
        Assert.Equal(InstallationStatuses.Scheduled, (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Status);
    }

    [Fact]
    public async Task S08_an_unsafe_site_or_a_difference_with_the_survey_blocks_the_start_until_the_technician_reassesses_it()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, projectId) = await ScheduledAsync(ctx);
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);
        var admin = await ctx.Scheduling.SeedStaffAsync("Dispatch admin", RoleCodes.Admin);
        var installs = ctx.Installations();

        Assert.Equal("VALIDATION_FAILED", (await installs.RecordSafetyCheckAsync(flow.TechnicianId, projectId, new SiteSafetyCheckInput(false, true, null), None)).ErrorCode);
        var photo = await ctx.VerifiedFileAsync(flow.TechnicianId, SmartSolar.Modules.Files.FilePurposes.InstallationEvidence);
        var reported = await installs.RecordSafetyCheckAsync(flow.TechnicianId, projectId,
            new SiteSafetyCheckInput(true, false, "Roof rafters rotten on the east side, differs from the survey", [photo]), None);
        Assert.True(reported.Succeeded, reported.ErrorCode + " " + reported.Message);
        Assert.Equal(InstallationErrorCodes.SiteIssueReported, reported.Value!.StartBlockedReason);
        Assert.Equal(InstallationErrorCodes.SiteIssueReported, (await installs.StartProjectAsync(flow.TechnicianId, projectId, None)).ErrorCode);
        // A confirmation at the start must say how the issue was resolved; the issue is recorded, staff are told, nothing financial happens.
        Assert.Equal("VALIDATION_FAILED",
            (await installs.StartProjectAsync(flow.TechnicianId, projectId, None, new SiteSafetyCheckInput(true, true, null))).ErrorCode);
        Assert.Equal("VALIDATION_FAILED",
            (await installs.StartProjectAsync(flow.TechnicianId, projectId, None, new SiteSafetyCheckInput(false, true, "unsafe"))).ErrorCode);
        var issue = await ctx.Db.InstallationEvents.AsNoTracking().SingleAsync(e => e.ProjectId == projectId && e.EventType == InstallationEventTypes.SiteSafetyIssueReported);
        Assert.Contains(photo.ToString(), issue.Detail);
        Assert.Contains(await ctx.Db.AfterSalesNotifications.AsNoTracking().Where(n => n.Type == InstallationEventTypes.SiteSafetyIssueReported).Select(n => n.RecipientUserId).ToListAsync(),
            id => id == admin.Id);
        Assert.Equal(0, await ctx.Db.UnappliedPayments.CountAsync() + await ctx.Db.RefundRecords.CountAsync());

        var started = await installs.StartProjectAsync(flow.TechnicianId, projectId, None, new SiteSafetyCheckInput(true, true, "Rafters replaced and re-inspected"));
        Assert.True(started.Succeeded, started.ErrorCode + " " + started.Message);
        Assert.Equal(InstallationStatuses.InProgress, started.Value!.Status);
    }

    [Fact]
    public async Task S09_the_legal_documents_the_survey_requires_cannot_be_bypassed_and_none_are_required_when_the_survey_says_so()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, projectId) = await ScheduledAsync(ctx, permits: "FIRE_SAFETY_APPROVAL");
        var installs = ctx.Installations();
        var staff = (await installs.GetForManagerAsync(projectId, None)).Value!;
        Assert.Equal(["FIRE_SAFETY_APPROVAL"], staff.Checklist.Where(i => i.IsRequired).Select(i => i.Code));
        Assert.Equal(["FIRE_SAFETY_APPROVAL"], staff.StartConditions!.MissingDocuments);
        Assert.Equal(InstallationErrorCodes.ChecklistIncomplete, (await installs.StartProjectAsync(flow.TechnicianId, projectId, None, InstallationTests.SafeSite)).ErrorCode);
        var fire = staff.Checklist.Single(i => i.Code == "FIRE_SAFETY_APPROVAL");
        // Not made optional, not waived by a note, not exempted without an approved rule.
        Assert.Equal(InstallationErrorCodes.PrerequisiteMandatory, (await installs.UpdateChecklistItemAsync(flow.Manager.Id, projectId, fire.ItemId, staff.Revision,
            new ChecklistUpdate(false, "PENDING", null, "not needed"), None)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ExemptionNotAuthorized, (await installs.UpdateChecklistItemAsync(flow.Manager.Id, projectId, fire.ItemId, staff.Revision,
            new ChecklistUpdate(true, "NOT_APPLICABLE", null, "small house"), None)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ChecklistIncomplete, (await installs.StartProjectAsync(flow.TechnicianId, projectId, None, InstallationTests.SafeSite)).ErrorCode);
        var document = await ctx.VerifiedFileAsync(flow.Manager.Id, SmartSolar.Modules.Files.FilePurposes.ProjectDocument, "pdf");
        Assert.True((await installs.UpdateChecklistItemAsync(flow.Manager.Id, projectId, fire.ItemId, staff.Revision,
            new ChecklistUpdate(true, "SATISFIED", document, "PCCC approval letter"), None)).Succeeded);
        Assert.True((await installs.StartProjectAsync(flow.TechnicianId, projectId, None, InstallationTests.SafeSite)).Succeeded);

        // A site the technician assessed as needing no legal document: nothing blocks on documents.
        await using var other = InstallationWorkflowTestContext.Create();
        var (noPermitFlow, noPermitProject) = await ScheduledAsync(other, permits: "");
        Assert.Empty((await other.Installations().GetForManagerAsync(noPermitProject, None)).Value!.StartConditions!.MissingDocuments);
        Assert.True((await other.Installations().StartProjectAsync(noPermitFlow.TechnicianId, noPermitProject, None, InstallationTests.SafeSite)).Succeeded);
    }

    [Fact]
    public async Task S05_S08_the_start_rechecks_the_contract_and_the_survey_not_only_the_screen()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, projectId) = await ScheduledAsync(ctx);
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);
        var requestId = await SurveyRequestOfAsync(ctx, flow.ContractId);
        // The survey no longer supports the installation (e.g. fire safety found NOT_SUITABLE): refused.
        await SetSurveyAsync(ctx, requestId, r => r.FireSafetySuitability = "NOT_SUITABLE");
        Assert.Equal(InstallationErrorCodes.SurveyNotValid, (await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None, InstallationTests.SafeSite)).ErrorCode);
        // Conditions not confirmed for the current version: refused.
        await SetSurveyAsync(ctx, requestId, r =>
        {
            r.FireSafetySuitability = "SUITABLE_WITH_CONDITIONS"; r.InstallationFeasibility = "FEASIBLE_WITH_CONDITIONS"; r.FeasibilityReasons = "Fire separation first";
        });
        Assert.Equal(InstallationErrorCodes.SurveyConditionsNotConfirmed,
            (await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None, InstallationTests.SafeSite)).ErrorCode);
        await SetSurveyAsync(ctx, requestId, r => { r.FireSafetySuitability = "SUITABLE"; r.InstallationFeasibility = "FEASIBLE"; });
        // Deposit not verified (as for a contract signed but not paid): refused, whatever the screen shows.
        var contract = await ctx.Db.CustomerContracts.SingleAsync(c => c.Id == flow.ContractId);
        contract.DepositPaidAt = null;   // readiness needs the verified deposit time
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        Assert.Equal(InstallationErrorCodes.ContractNotPaid, (await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None, InstallationTests.SafeSite)).ErrorCode);
        Assert.Equal(InstallationStatuses.Scheduled, (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Status);
    }

    [Fact]
    public async Task S18_a_project_left_with_an_old_readiness_decision_or_readiness_items_is_not_stuck()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (flow, projectId) = await ScheduledAsync(ctx);
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);
        // As stored by Business V3: a REJECTED readiness decision and the four readiness items still PENDING and required.
        var old = await ctx.Db.InstallationProjects.SingleAsync(p => p.Id == projectId);
        (old.ReadinessStatus, old.ReadinessReason, old.ReadinessDecidedByUserId, old.ReadinessDecidedAt) =
            (ReadinessStatuses.Rejected, "old decision", flow.Manager.Id, DateTimeOffset.UtcNow);
        foreach (var code in DefaultInstallationPlan.RetiredReadinessCodes)
            ctx.Db.InstallationChecklistItems.Add(new InstallationChecklistItem { Id = Guid.NewGuid(), ProjectId = projectId, Code = code, Title = code, IsRequired = true,
                Status = ChecklistStatuses.Pending });
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var started = await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None, InstallationTests.SafeSite);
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
