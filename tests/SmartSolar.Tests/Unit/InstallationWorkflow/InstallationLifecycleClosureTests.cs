using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.SchedulingTestContext;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Flow 2 installation lifecycle scenarios that complete the Normal / Abnormal / Boundary coverage (2026-12-14 unit-test expansion): the technician's
/// acceptance window, an idempotent start, declining a pending assignment, the Manager's return to rework and the customer's acceptance refusals.
/// Test names carry the scenario kind (<c>_N_</c>, <c>_A_</c>, <c>_B_</c>). Production handlers on SQLite with a fixed clock; data is SYNTHETIC.
/// </summary>
public sealed class InstallationLifecycleClosureTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Wed = Day.AddDays(1);

    /// <summary>A PAID contract's project assigned to a technician for Wed 08:00–17:00, not yet answered (PENDING_TECHNICIAN_ACCEPTANCE).</summary>
    private static async Task<(InstallationTests.Paid Paid, Guid ProjectId, Guid Technician)> AssignedAsync(InstallationWorkflowTestContext ctx)
    {
        var paid = await InstallationTests.PaidContractAsync(ctx);
        var technician = await ctx.Scheduling.SeedTechnicianAsync("Installer", BinhTan);
        var project = (await ctx.Installations().CreateProjectAsync(paid.ManagerId, paid.ContractId, None)).Value!;
        var assigned = await ctx.Installations().AssignAsync(paid.ManagerId, project.ProjectId,
            new AssignTechnicianInput(technician.Id, At(8, 0, Wed), At(17, 0, Wed), null, project.Revision), None);
        Assert.True(assigned.Succeeded, assigned.Message + " " + JsonSerializer.Serialize(assigned.Details));
        return (paid, project.ProjectId, technician.Id);
    }

    /// <summary>Scheduled, started, evidenced, contracted equipment registered and the completion reported: PENDING_CUSTOMER_ACCEPTANCE.</summary>
    private static async Task<(InstallationTests.Paid Paid, Guid ProjectId, Guid Technician)> CompletionReportedAsync(InstallationWorkflowTestContext ctx)
    {
        var (paid, project, technician, _) = await InstallationTests.ScheduledAsync(ctx);
        await InstallationTests.StartAsync(ctx, project.ProjectId, technician);
        await InstallationTests.AddCompletionEvidenceAsync(ctx, project.ProjectId, technician);
        Assert.True((await InstallationTests.RegisterPanelAndInverterAsync(ctx, project.ProjectId, technician)).Succeeded);
        var reported = await ctx.Installations().ReportCompletionAsync(technician, project.ProjectId, "Done", null, None);
        Assert.True(reported.Succeeded, reported.Message);
        return (paid, project.ProjectId, technician);
    }

    private static async Task<InstallationProject> ProjectAsync(InstallationWorkflowTestContext ctx, Guid projectId)
        => await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId);

    [Fact]
    public async Task AcceptAssignment_B_the_assignment_can_be_accepted_until_one_minute_before_its_end_and_not_at_its_end()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (_, projectId, technician) = await AssignedAsync(ctx);

        ctx.Clock.Now = At(17, 0, Wed).ToUniversalTime();                                   // exactly the end of the assigned interval
        Assert.Equal(InstallationErrorCodes.InvalidState, (await ctx.Installations().AcceptAssignmentAsync(technician, projectId, null, None)).ErrorCode);
        Assert.Equal(InstallationStatuses.PendingTechnicianAcceptance, (await ProjectAsync(ctx, projectId)).Status);

        ctx.Clock.Now = At(16, 59, Wed).ToUniversalTime();                                  // the last minute inside the interval
        var accepted = await ctx.Installations().AcceptAssignmentAsync(technician, projectId, null, None);
        Assert.True(accepted.Succeeded, accepted.Message);
        var stored = await ProjectAsync(ctx, projectId);
        Assert.Equal((InstallationStatuses.Scheduled, ctx.Clock.GetUtcNow()), (stored.Status, stored.TechnicianAcceptedAt!.Value));
    }

    [Fact]
    public async Task StartProject_B_starting_an_already_started_installation_again_changes_nothing()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (_, project, technician, _) = await InstallationTests.ScheduledAsync(ctx);
        await InstallationTests.StartAsync(ctx, project.ProjectId, technician);
        var first = await ProjectAsync(ctx, project.ProjectId);
        ctx.Clock.Now = ctx.Clock.Now.AddMinutes(30);

        var again = await ctx.Installations().StartProjectAsync(technician, project.ProjectId, None);

        Assert.True(again.Succeeded, again.Message);
        var stored = await ProjectAsync(ctx, project.ProjectId);
        Assert.Equal((InstallationStatuses.InProgress, first.StartedAt, first.Revision), (stored.Status, stored.StartedAt, stored.Revision));
        Assert.Single(await ctx.Db.InstallationEvents.AsNoTracking()
            .Where(e => e.ProjectId == project.ProjectId && e.EventType == InstallationEventTypes.ProjectStarted).ToListAsync());
    }

    [Fact]
    public async Task DeclineAssignment_N_a_pending_assignment_is_declined_with_its_reason_and_the_project_waits_for_a_new_technician()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (_, projectId, technician) = await AssignedAsync(ctx);

        var declined = await ctx.Installations().DeclineAssignmentAsync(technician, projectId, "  On leave that week  ", null, None);

        Assert.True(declined.Succeeded, declined.Message);
        var stored = await ProjectAsync(ctx, projectId);
        Assert.Equal((InstallationStatuses.PendingAssignment, (Guid?)null, (DateTimeOffset?)null),
            (stored.Status, stored.ResponsibleTechnicianUserId, stored.TechnicianAcceptedAt));
        var assignment = await ctx.Db.InstallationAssignments.AsNoTracking().SingleAsync(a => a.ProjectId == projectId);
        Assert.Equal((AssignmentStatuses.Declined, "On leave that week"), (assignment.Status, assignment.ResponseReason));
        Assert.NotNull(assignment.ClosedAt);
    }

    [Fact]
    public async Task ReturnToRework_N_the_manager_returns_a_reported_installation_to_rework_with_a_reason()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (paid, projectId, _) = await CompletionReportedAsync(ctx);
        var revision = (await ProjectAsync(ctx, projectId)).Revision;

        var rework = await ctx.Installations().ReturnToReworkAsync(paid.ManagerId, projectId, revision, "  Inverter cable not fixed  ", None);

        Assert.True(rework.Succeeded, rework.Message);
        Assert.Equal(InstallationStatuses.ReworkRequired, rework.Value!.Status);
        var acceptance = await ctx.Db.InstallationAcceptances.AsNoTracking().SingleAsync(a => a.ProjectId == projectId);
        Assert.Equal((AcceptanceDecisions.ReworkRequested, "Inverter cable not fixed"), (acceptance.Decision, acceptance.Reason));
        Assert.Null((await ProjectAsync(ctx, projectId)).HandoverAt);
    }

    [Fact]
    public async Task DecideAcceptance_A_invalid_decisions_another_user_and_a_project_not_waiting_for_acceptance_are_refused()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (paid, projectId, technician) = await CompletionReportedAsync(ctx);
        var installs = ctx.Installations();

        Assert.Equal(CommonErrorCodes.ValidationFailed, (await installs.DecideAcceptanceAsync(paid.CustomerId, projectId,
            new CustomerAcceptanceInput("MAYBE", null, null, null), None)).ErrorCode);
        Assert.Equal(CommonErrorCodes.ValidationFailed, (await installs.DecideAcceptanceAsync(paid.CustomerId, projectId,
            new CustomerAcceptanceInput(CustomerAcceptanceDecisions.RequestRework, "   ", null, null), None)).ErrorCode);   // rework needs a reason
        Assert.Equal(CommonErrorCodes.ValidationFailed, (await installs.DecideAcceptanceAsync(paid.CustomerId, projectId,
            new CustomerAcceptanceInput(CustomerAcceptanceDecisions.Accept, null, [Guid.NewGuid()], null), None)).ErrorCode);   // evidence only on rework
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await installs.DecideAcceptanceAsync(technician, projectId,
            new CustomerAcceptanceInput(CustomerAcceptanceDecisions.Accept, null, null, null), None)).ErrorCode);
        Assert.Equal(InstallationStatuses.PendingCustomerAcceptance, (await ProjectAsync(ctx, projectId)).Status);   // nothing decided

        Assert.True((await InternalAcceptance.AcceptAsync(ctx, projectId)).Succeeded);
        Assert.Equal(InstallationErrorCodes.InvalidState, (await installs.DecideAcceptanceAsync(paid.CustomerId, projectId,
            new CustomerAcceptanceInput(CustomerAcceptanceDecisions.Accept, null, null, null), None)).ErrorCode);    // already completed
    }

    [Fact]
    public async Task DeclineAssignment_B_a_reason_longer_than_500_characters_is_kept_to_500()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (_, projectId, technician) = await AssignedAsync(ctx);
        var reason = new string('d', 499) + "E";

        var declined = await ctx.Installations().DeclineAssignmentAsync(technician, projectId, "  " + reason + "-cut  ", null, None);

        Assert.True(declined.Succeeded, declined.Message);
        Assert.Equal(reason, (await ctx.Db.InstallationAssignments.AsNoTracking().SingleAsync(a => a.ProjectId == projectId)).ResponseReason);
    }

    [Fact]
    public async Task ReturnToRework_B_a_reason_of_exactly_500_characters_is_accepted_and_501_are_refused()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (paid, projectId, _) = await CompletionReportedAsync(ctx);
        var revision = (await ProjectAsync(ctx, projectId)).Revision;
        var reason = new string('w', 499) + "E";

        var tooLong = await ctx.Installations().ReturnToReworkAsync(paid.ManagerId, projectId, revision, reason + "x", None);
        Assert.Equal(CommonErrorCodes.ValidationFailed, tooLong.ErrorCode);
        Assert.Equal(InstallationStatuses.PendingCustomerAcceptance, (await ProjectAsync(ctx, projectId)).Status);
        var rework = await ctx.Installations().ReturnToReworkAsync(paid.ManagerId, projectId, revision, reason, None);

        Assert.True(rework.Succeeded, rework.Message);
        Assert.Equal(reason, (await ctx.Db.InstallationAcceptances.AsNoTracking().SingleAsync(a => a.ProjectId == projectId)).Reason);
    }
}
