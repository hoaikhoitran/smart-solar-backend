using Microsoft.EntityFrameworkCore;
using SmartSolar.Api.Controllers;
using SmartSolar.Modules.Common.Time;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Product Owner decisions on installations: the installed equipment is exactly the signed contract's (2026-12-14: post-signing substitution was removed,
/// and under Option B a substitution approved before that date is audit history only and authorizes nothing for an open installation). D-10 message
/// time formatting.
/// </summary>
public sealed class ApprovedInstallationPolicyTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_product_the_contract_does_not_list_is_refused_at_registration_and_only_the_signed_equipment_is_installed()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        await using var _ = ctx;
        var (paid, project, tech, _) = await InstallationTests.ScheduledAsync(ctx);
        var installs = ctx.Installations();
        await InstallationTests.StartAsync(ctx, project.ProjectId, tech);
        await InstallationTests.AddCompletionEvidenceAsync(ctx, project.ProjectId, tech);
        var quotationId = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == project.ContractId)).QuotationId;
        var lines = await ctx.Db.QuotationLines.AsNoTracking().Where(l => l.QuotationId == quotationId).ToListAsync();
        var panel = lines.Single(l => l.Quantity == 12m).ProductId!.Value;
        var contractedInverterId = lines.Single(l => l.Quantity == 1m).ProductId!.Value;
        var contractedInverter = await ctx.Db.Products.AsNoTracking().SingleAsync(p => p.Id == contractedInverterId);
        var otherInverter = await QuotationTests.InverterAsync(ctx, "SUN-OTHER", 14_000_000m);
        var panels = Enumerable.Range(1, 12).Select(i => new AssetInput("PANEL", panel, "Jinko", "Tiger Neo", $"SUB-PNL-{i:00}", null, null)).ToList();

        // The technician tries another inverter model than the signed one: the whole registration is refused, nothing is stored, no approval exists.
        var refused = await installs.RegisterAssetsAsync(tech, project.ProjectId,
            panels.Append(new AssetInput("INVERTER", otherInverter.Id, "Huawei", "SUN-OTHER", "SUB-INV-01", null, null)).ToList(), None);
        Assert.Equal(InstallationErrorCodes.EquipmentNotContracted, refused.ErrorCode);
        Assert.Equal(409, OperationResultControllerBase.StatusFor(refused.ErrorCode!));
        Assert.False(await ctx.Db.InstalledAssets.AnyAsync(a => a.ProjectId == project.ProjectId));

        // The signed inverter (another physical unit of the contracted product is fine): the comparison matches and the handover needs no approval.
        Assert.True((await installs.RegisterAssetsAsync(tech, project.ProjectId,
            panels.Append(new AssetInput("INVERTER", contractedInverter.Id, contractedInverter.Brand!, contractedInverter.Model!, "SUB-INV-02", null, null)).ToList(), None)).Succeeded);
        var staff = (await installs.GetForManagerAsync(project.ProjectId, None)).Value!;
        Assert.Equal((EquipmentComparisonStatuses.Matches, 0, (InstallationApprovalStep?)null), (staff.Equipment!.Status, staff.Equipment.Differences.Count, staff.Equipment.ManagerApproval));
        Assert.True((await installs.ReportCompletionAsync(tech, project.ProjectId, "Installed", null, None)).Succeeded);
        Assert.True((await InternalAcceptance.AcceptAsync(ctx, project.ProjectId, paid.ManagerId)).Succeeded);
        Assert.Equal(InstallationStatuses.Completed, (await installs.GetForCustomerAsync(paid.CustomerId, project.ProjectId, None)).Value!.Status);

        // History: the contracted quotation is unchanged; no substitution record, event or customer notification was produced.
        Assert.Equal(1m, (await ctx.Db.QuotationLines.AsNoTracking().SingleAsync(l => l.QuotationId == quotationId && l.ProductId == contractedInverter.Id)).Quantity);
        Assert.False(await ctx.Db.EquipmentSubstitutions.AnyAsync(x => x.ProjectId == project.ProjectId));
        Assert.DoesNotContain(await ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.ProjectId == project.ProjectId).ToListAsync(),
            e => e.EventType == InstallationEventTypes.SubstitutionApproved);
        Assert.False(await ctx.Db.AfterSalesNotifications.AnyAsync(n => n.RecipientUserId == paid.CustomerId
            && n.Type == SmartSolar.Modules.Common.Notifications.CustomerNotificationTypes.EquipmentSubstitutionRecorded));
        Assert.Equal(contractedInverter.Id, (await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.ProjectId == project.ProjectId && a.AssetType == "INVERTER")).ProductId);
    }

    [Fact]
    public async Task A_missing_contracted_unit_blocks_completion_until_it_is_installed_and_a_historical_approval_is_superseded_with_history_kept()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        await using var _ = ctx;
        var (paid, project, tech, _) = await InstallationTests.ScheduledAsync(ctx);
        var installs = ctx.Installations();
        await InstallationTests.StartAsync(ctx, project.ProjectId, tech);
        await InstallationTests.AddCompletionEvidenceAsync(ctx, project.ProjectId, tech);
        // 11 panels for 12 contracted, plus the inverter: a quantity difference.
        var quotationId = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == project.ContractId)).QuotationId;
        var lines = await ctx.Db.QuotationLines.AsNoTracking().Where(l => l.QuotationId == quotationId).ToListAsync();
        var panel = lines.Single(l => l.Quantity == 12m).ProductId!.Value;
        var inverterId = lines.Single(l => l.Quantity == 1m).ProductId!.Value;
        var inverter = await ctx.Db.Products.AsNoTracking().SingleAsync(p => p.Id == inverterId);
        Assert.True((await installs.RegisterAssetsAsync(tech, project.ProjectId, Enumerable.Range(1, 11)
            .Select(i => new AssetInput("PANEL", panel, "Jinko", "Tiger Neo", $"Q-PNL-{i:00}", null, null))
            .Append(new AssetInput("INVERTER", inverter.Id, inverter.Brand!, inverter.Model!, "Q-INV-01", null, null)).ToList(), None)).Succeeded);
        var staff = (await installs.GetForManagerAsync(project.ProjectId, None)).Value!;
        Assert.Equal(EquipmentComparisonStatuses.Mismatch, staff.Equipment!.Status);
        Assert.Equal((12m, 11), (Assert.Single(staff.Equipment.Differences).ContractedQuantity, staff.Equipment.Differences[0].InstalledQuantity));

        // An approval of exactly this comparison recorded before 2026-12-14 authorizes nothing: completion stays refused (409), the approval is history.
        await HistoricalSubstitution.SeedAsync(ctx, project.ProjectId, paid.ManagerId, staff.Equipment.Fingerprint, "One panel damaged in transport");
        var withApproval = (await installs.GetForManagerAsync(project.ProjectId, None)).Value!.Equipment!;
        Assert.Equal((EquipmentComparisonStatuses.Mismatch, "One panel damaged in transport"), (withApproval.Status, withApproval.ManagerApproval!.Reason));
        var report = await installs.ReportCompletionAsync(tech, project.ProjectId, "Installed", null, None);
        Assert.Equal(InstallationErrorCodes.ContractedEquipmentMismatch, report.ErrorCode);
        Assert.Equal(409, OperationResultControllerBase.StatusFor(report.ErrorCode!));

        // Installing the 12th contracted panel completes the signed equipment: the old approval is superseded (kept), and completion goes through.
        Assert.True((await installs.RegisterAssetsAsync(tech, project.ProjectId, [new AssetInput("PANEL", panel, "Jinko", "Tiger Neo", "Q-PNL-12", null, null)], None)).Succeeded);
        var records = await ctx.Db.EquipmentSubstitutions.AsNoTracking().Where(x => x.ProjectId == project.ProjectId).ToListAsync();
        Assert.Equal(EquipmentSubstitutionStatuses.Superseded, Assert.Single(records).Status);
        staff = (await installs.GetForManagerAsync(project.ProjectId, None)).Value!;
        Assert.Equal(EquipmentComparisonStatuses.Matches, staff.Equipment!.Status);
        Assert.Single(staff.Equipment.History!);   // the history stays visible to staff
        Assert.True((await installs.ReportCompletionAsync(tech, project.ProjectId, "Installed", null, None)).Succeeded);

        // The database still allows at most one active (historical) substitution per project.
        var stale = records[0];
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            for (var i = 0; i < 2; i++)
                ctx.Db.EquipmentSubstitutions.Add(new EquipmentSubstitution
                {
                    Id = Guid.NewGuid(), ProjectId = project.ProjectId, ContractId = project.ContractId, QuotationId = quotationId, Fingerprint = new string('a', 32),
                    Status = EquipmentSubstitutionStatuses.CustomerApprovalPending, ManagerUserId = paid.ManagerId, ManagerReason = "x",
                    ManagerApprovedAt = stale.ManagerApprovedAt, CreatedAt = stale.CreatedAt, UpdatedAt = stale.CreatedAt,
                });
            await ctx.Db.SaveChangesAsync();
        });
        ctx.Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task An_installation_matching_the_contract_is_handed_over_and_a_unit_beyond_the_contracted_quantity_is_refused()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        await using var _ = ctx;
        var (paid, project, tech, _) = await InstallationTests.ScheduledAsync(ctx);
        var installs = ctx.Installations();
        await InstallationTests.StartAsync(ctx, project.ProjectId, tech);
        await InstallationTests.AddCompletionEvidenceAsync(ctx, project.ProjectId, tech);
        Assert.True((await InstallationTests.RegisterPanelAndInverterAsync(ctx, project.ProjectId, tech)).Succeeded);
        var staff = (await installs.GetForManagerAsync(project.ProjectId, None)).Value!;
        Assert.Equal((EquipmentComparisonStatuses.Matches, 0), (staff.Equipment!.Status, staff.Equipment.Differences.Count));

        // A 13th unit of the contracted panel exceeds the signed quantity: refused, the count stays 12.
        var panel = await ctx.Db.InstalledAssets.AsNoTracking().FirstAsync(a => a.ProjectId == project.ProjectId && a.AssetType == "PANEL");
        var extra = await installs.RegisterAssetsAsync(tech, project.ProjectId, [new AssetInput("PANEL", panel.ProductId, "Jinko", "Tiger Neo", "EXTRA-PNL-13", null, null)], None);
        Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded, extra.ErrorCode);
        Assert.Equal(12, await ctx.Db.InstalledAssets.CountAsync(a => a.ProjectId == project.ProjectId && a.AssetType == "PANEL"));

        Assert.True((await installs.ReportCompletionAsync(tech, project.ProjectId, "Installed", null, None)).Succeeded);
        Assert.True((await InternalAcceptance.AcceptAsync(ctx, project.ProjectId, paid.ManagerId)).Succeeded);
        Assert.False(await ctx.Db.EquipmentSubstitutions.AnyAsync(x => x.ProjectId == project.ProjectId));
    }

    [Fact]
    public async Task An_open_acceptance_with_a_difference_is_refused_even_with_a_historical_approval_and_completed_projects_keep_their_history_label()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        await using var _ = ctx;
        var (paid, project, tech, _) = await InstallationTests.ScheduledAsync(ctx);
        var installs = ctx.Installations();
        await InstallationTests.StartAsync(ctx, project.ProjectId, tech);
        await InstallationTests.AddCompletionEvidenceAsync(ctx, project.ProjectId, tech);
        Assert.True((await InstallationTests.RegisterPanelAndInverterAsync(ctx, project.ProjectId, tech)).Succeeded);
        Assert.True((await installs.ReportCompletionAsync(tech, project.ProjectId, "Installed", null, None)).Succeeded);

        // An inverter registered before assets had to reference the catalog (legacy data, written directly).
        var legacy = await ctx.Db.InstalledAssets.SingleAsync(a => a.ProjectId == project.ProjectId && a.AssetType == "INVERTER");
        var contractedInverter = legacy.ProductId;
        legacy.ProductId = null;
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();

        // The acceptance is refused; a historical Manager approval of exactly this comparison does not change that (Option B, no bypass).
        Assert.Equal(InstallationErrorCodes.ContractedEquipmentMismatch, (await InternalAcceptance.AcceptAsync(ctx, project.ProjectId, paid.ManagerId)).ErrorCode);
        var pending = (await installs.GetForManagerAsync(project.ProjectId, None)).Value!.Equipment!;
        await HistoricalSubstitution.SeedAsync(ctx, project.ProjectId, paid.ManagerId, pending.Fingerprint, "Legacy registration without catalog link");
        Assert.Equal(EquipmentComparisonStatuses.Mismatch, (await installs.GetForManagerAsync(project.ProjectId, None)).Value!.Equipment!.Status);
        Assert.Equal(InstallationErrorCodes.ContractedEquipmentMismatch, (await InternalAcceptance.AcceptAsync(ctx, project.ProjectId, paid.ManagerId)).ErrorCode);
        Assert.Equal(InstallationStatuses.PendingCustomerAcceptance, (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == project.ProjectId)).Status);
        // Linking the device to the contracted product again repairs the data: the handover goes through.
        var repaired = await ctx.Db.InstalledAssets.SingleAsync(a => a.ProjectId == project.ProjectId && a.AssetType == "INVERTER");
        repaired.ProductId = contractedInverter;
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        Assert.True((await InternalAcceptance.AcceptAsync(ctx, project.ProjectId, paid.ManagerId)).Succeeded);

        // Projects handed over before the rule: a difference nobody approved reads NOT_CHECKED_AT_HANDOVER, an approved one SUBSTITUTION_APPROVED (history).
        var ctx2 = InstallationWorkflowTestContext.Create();
        await using var __ = ctx2;
        var (paid2, project2, tech2, _) = await InstallationTests.ScheduledAsync(ctx2);
        var installs2 = ctx2.Installations();
        await InstallationTests.StartAsync(ctx2, project2.ProjectId, tech2);
        await InstallationTests.AddCompletionEvidenceAsync(ctx2, project2.ProjectId, tech2);
        Assert.True((await InstallationTests.RegisterPanelAndInverterAsync(ctx2, project2.ProjectId, tech2)).Succeeded);
        Assert.True((await installs2.ReportCompletionAsync(tech2, project2.ProjectId, "Installed", null, None)).Succeeded);
        Assert.True((await InternalAcceptance.AcceptAsync(ctx2, project2.ProjectId, paid2.ManagerId)).Succeeded);
        var old = await ctx2.Db.InstalledAssets.SingleAsync(a => a.ProjectId == project2.ProjectId && a.AssetType == "INVERTER");
        old.ProductId = null;
        await ctx2.Db.SaveChangesAsync();
        ctx2.Db.ChangeTracker.Clear();
        var handedOver = (await installs2.GetForManagerAsync(project2.ProjectId, None)).Value!.Equipment!;
        Assert.Equal(EquipmentComparisonStatuses.NotCheckedAtHandover, handedOver.Status);
        await HistoricalSubstitution.SeedAsync(ctx2, project2.ProjectId, paid2.ManagerId, handedOver.Fingerprint, "Approved at the time");
        Assert.Equal(EquipmentComparisonStatuses.Approved, (await installs2.GetForManagerAsync(project2.ProjectId, None)).Value!.Equipment!.Status);
        Assert.Equal(InstallationStatuses.Completed, (await installs2.GetForCustomerAsync(paid2.CustomerId, project2.ProjectId, None)).Value!.Status);
    }

    // ------------------------------------------------------------------ D-10

    [Theory]
    [InlineData("2026-10-20T03:00:00Z", "10:00 20/10/2026 (GMT+07:00)")]
    [InlineData("2026-10-31T17:00:00Z", "00:00 01/11/2026 (GMT+07:00)")]   // month boundary in Vietnam, still October in UTC
    [InlineData("2026-12-31T17:30:00Z", "00:30 01/01/2027 (GMT+07:00)")]   // year boundary
    [InlineData("2027-02-28T16:59:00Z", "23:59 28/02/2027 (GMT+07:00)")]
    public void Message_times_are_written_in_the_business_time_zone_with_the_offset(string utc, string expected)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
        Assert.Equal(expected, DisplayTime.Format(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture), zone));
        // The same instant with another offset formats identically: only the instant matters.
        Assert.Equal(expected, DisplayTime.Format(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture).ToOffset(TimeSpan.FromHours(-5)), zone));
    }
}
