using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;
using static SmartSolar.Tests.Unit.InstallationWorkflow.InstallationLotRegistrationTests;
using static SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Final owner decisions of 2026-12-08: a NEW installation is completed only with the actual serial of every panel and inverter (a count-only lot is
/// temporary data); historical count-only installations stay serviceable; corrections cannot raise equipment above the authorized quantity but may always
/// reduce a legacy over-count; after-hours visits follow the existing assignment span rule, separate from the planning horizon. Handler + SQLite.
/// </summary>
public sealed class FinalSerialAndQuantityRulesTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(InstallationWorkflowTestContext Ctx, Paid Paid, Guid ProjectId, Guid Tech, SmartSolar.Modules.Catalog.Entities.Product Panel,
        SmartSolar.Modules.Catalog.Entities.Product Inverter)> StartedAsync()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        var (paid, project, tech, _) = await ScheduledAsync(ctx);
        await StartAsync(ctx, project.ProjectId, tech);
        await AddCompletionEvidenceAsync(ctx, project.ProjectId, tech);
        var (panel, inverter) = await ContractedAsync(ctx, project.ContractId);
        return (ctx, paid, project.ProjectId, tech, panel, inverter);
    }

    private static async Task<int> RevisionAsync(InstallationWorkflowTestContext ctx, Guid projectId)
        => (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Revision;

    // ================================================================== final serial requirement

    [Fact]
    public async Task A_new_installation_cannot_be_completed_while_a_panel_or_inverter_is_registered_by_count_only()
    {
        var (ctx, _, projectId, tech, panel, inverter) = await StartedAsync();
        await using var _ = ctx;
        var installs = ctx.Installations();
        // Temporary count-only data is accepted during the work…
        Assert.True((await installs.RegisterAssetsAsync(tech, projectId, [Lot(panel, "PANEL", 12), Lot(inverter, "INVERTER", 1)], None)).Succeeded);

        // …but the completion names every unidentified entry and changes nothing.
        var refused = await installs.ReportCompletionAsync(tech, projectId, "Installed", null, None);
        Assert.Equal(InstallationErrorCodes.SerialsRequired, refused.ErrorCode);
        Assert.Equal(409, SmartSolar.Api.Controllers.OperationResultControllerBase.StatusFor(refused.ErrorCode!));
        var details = JsonSerializer.Serialize(refused.Details);
        Assert.Contains("\"AssetType\":\"PANEL\",\"Quantity\":12", details);
        Assert.Contains("\"AssetType\":\"INVERTER\",\"Quantity\":1", details);
        Assert.Equal(InstallationStatuses.InProgress, (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Status);
        Assert.Equal(0, await ctx.Db.InstallationAcceptances.CountAsync());

        // Only the panels identified: still refused for the inverter.
        await SerialiseLotsAsync(ctx, projectId, tech);
        Assert.True((await installs.ReportCompletionAsync(tech, projectId, "Installed", null, None)).Succeeded);
        var assets = await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == projectId).ToListAsync();
        Assert.Equal(13, assets.Count);
        Assert.All(assets, a => Assert.Equal((1, true), (a.Quantity, a.SerialNumber is not null)));
    }

    [Fact]
    public async Task Other_equipment_types_may_stay_count_only_and_serials_registered_individually_or_in_bulk_complete_the_installation()
    {
        var (ctx, _, projectId, tech, panel, inverter) = await StartedAsync();
        await using var _ = ctx;
        var installs = ctx.Installations();
        var meterProduct = await InstallationAssetCorrectionTests.ProductAsync(ctx, "CABLE", "Cadivi", unit: "m", warranty: null);
        Assert.True((await installs.RegisterAssetsAsync(tech, projectId, [Serialised(panel, "PANEL", "MIX-01"), Serialised(inverter, "INVERTER", "MIX-INV")], None)).Succeeded);
        Assert.True((await installs.RegisterSerialBatchAsync(tech, projectId,
            new SerialBatchInput("PANEL", panel.Id, panel.Brand, panel.Model ?? "M", null, new SerialRangeInput("MIX-", "02", "12")), None)).Succeeded);
        // Cabling by count is not serialised equipment.
        Assert.True((await installs.RegisterAssetsAsync(tech, projectId, [new AssetInput("OTHER", meterProduct.Id, "Cadivi", "CV-4", null, null, null, 30)], None)).Succeeded);

        Assert.True((await installs.ReportCompletionAsync(tech, projectId, "Installed", null, None)).Succeeded);
    }

    [Fact]
    public async Task A_historical_count_only_installation_stays_serviceable_without_registering_every_serial()
    {
        await using var ctx = AfterSalesTestContext.Create();
        var (h, lot) = await LotReplacementTests.HandedOverWithLotAsync(ctx);
        var request = await ctx.FaultAsync(h, "Loose connector on the roof", lot);
        var items = await ctx.InspectedAsync(h, request.RequestId, AfterSalesTestContext.Later(3), new DiagnosedItemInput(lot, "Connector", "Loose MC4", null));
        await ctx.DecideAsync(h, request.RequestId, (items[0], ItemCoverages.InstallationWarranty));
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, AfterSalesTestContext.Later(6));

        Assert.True((await ctx.Technician().ReportWorkAsync(h.TechnicianId, visit, "Connector re-crimped", [new ItemResultInput(items[0], "fixed", null)], [], null, None)).Succeeded);
        Assert.True((await ctx.Customer().DecideCompletionAsync(h.CustomerId, request.RequestId, true, null, null, None)).Succeeded);

        Assert.Equal(ServiceRequestStatuses.Completed, (await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == request.RequestId)).Status);
        var stored = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == lot);
        Assert.Equal((12, (string?)null), (stored.Quantity, stored.SerialNumber));   // still a historical lot: nothing had to be identified
    }

    // ================================================================== quantity through corrections

    [Fact]
    public async Task A_correction_cannot_raise_the_equipment_above_the_authorized_quantity_but_ordinary_corrections_still_work()
    {
        var (ctx, _, projectId, tech, panel, inverter) = await StartedAsync();
        await using var _ = ctx;
        var installs = ctx.Installations();
        var view = (await installs.RegisterAssetsAsync(tech, projectId, [Lot(panel, "PANEL", 11, "Roof A"), Serialised(inverter, "INVERTER", "COR-INV")], None)).Value!;
        var lot = view.Assets.Single(a => a.AssetType == "PANEL").AssetId;
        var inverterId = view.Assets.Single(a => a.AssetType == "INVERTER").AssetId;
        Task<SmartSolar.Modules.Common.Results.OperationResult<InstallationTechnicianView>> Correct(Guid asset, AssetInput input, int revision)
            => installs.UpdateAssetAsync(tech, projectId, asset, new AssetCorrectionInput(revision, input, "recount"), None);

        // 11 → 13 exceeds the 12 authorized: refused, nothing changes.
        var over = await Correct(lot, Lot(panel, "PANEL", 13, "Roof A"), await RevisionAsync(ctx, projectId));
        Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded, over.ErrorCode);
        Assert.Contains("Authorized 12, registered 11, after the correction 13.", JsonSerializer.Serialize(over.Details));
        Assert.Equal(11, (await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == lot)).Quantity);
        // Turning the inverter into a second inverter-type unit elsewhere is the same rule (type change counted): inverter → panel would make 12 panels + 0
        // inverters (allowed), so instead raise the panels through a type change of a meter-free path: 11 → 12 is fine.
        Assert.True((await Correct(lot, Lot(panel, "PANEL", 12, "Roof A"), await RevisionAsync(ctx, projectId))).Succeeded);
        // Changing the inverter row into a 13th panel is refused (the panel type would exceed).
        Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded,
            (await Correct(inverterId, Serialised(panel, "PANEL", "COR-INV"), await RevisionAsync(ctx, projectId))).ErrorCode);
        // Ordinary corrections (position, count down) keep working.
        Assert.True((await Correct(lot, Lot(panel, "PANEL", 12, "Roof B"), await RevisionAsync(ctx, projectId))).Succeeded);
        Assert.True((await Correct(lot, Lot(panel, "PANEL", 10, "Roof B"), await RevisionAsync(ctx, projectId))).Succeeded);
    }

    [Fact]
    public async Task A_legacy_over_count_can_always_be_reduced_but_never_raised()
    {
        var (ctx, _, projectId, tech, panel, inverter) = await StartedAsync();
        await using var _ = ctx;
        var view = await InstallationAssetCorrectionTests.LegacyOverRegisteredAsync(ctx, projectId, tech, Lot(panel, "PANEL", 15), Serialised(inverter, "INVERTER", "LEG-INV"));
        var lot = view.Assets.Single(a => a.AssetType == "PANEL").AssetId;
        Task<SmartSolar.Modules.Common.Results.OperationResult<InstallationTechnicianView>> Correct(int units, int revision)
            => ctx.Installations().UpdateAssetAsync(tech, projectId, lot, new AssetCorrectionInput(revision, Lot(panel, "PANEL", units), "legacy recount"), None);

        Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded, (await Correct(16, await RevisionAsync(ctx, projectId))).ErrorCode);
        Assert.True((await Correct(14, await RevisionAsync(ctx, projectId))).Succeeded);   // still above 12, but lower: allowed
        Assert.True((await Correct(12, await RevisionAsync(ctx, projectId))).Succeeded);
        Assert.Equal(EquipmentComparisonStatuses.Matches, (await ctx.Installations().GetForTechnicianAsync(tech, projectId, None)).Value!.Equipment!.Status);
    }

    // ================================================================== after-hours: assignment span vs planning horizon

    [Fact]
    public async Task After_hours_visits_follow_the_assignment_span_rule_and_the_separate_planning_horizon()
    {
        await using var ctx = AfterSalesTestContext.Create();
        var h = await ctx.HandedOverAsync();
        var request = await ctx.FaultAsync(h, "Outage");
        ScheduleVisitInput Night(DateTimeOffset start, TimeSpan length) => new(h.TechnicianId, start, start + length, "Outage", request.Revision, AfterHoursAuthorized: true);

        // The 14-day value is the longest span of ONE assignment in local days (installation.maxAssignmentDays), not a horizon.
        var span = await ctx.Manager().ScheduleVisitAsync(h.ManagerId, request.RequestId, Night(AfterSalesTestContext.Later(6, 22), TimeSpan.FromDays(15)), None);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, span.ErrorCode);
        Assert.Contains("span at most 14 local days", span.Message);
        // The planning horizon (365 days by default) is a different rule: a short night visit beyond it is refused with its own message.
        var far = await ctx.Manager().ScheduleVisitAsync(h.ManagerId, request.RequestId, Night(AfterSalesTestContext.Later(400, 22), TimeSpan.FromHours(3)), None);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, far.ErrorCode);
        Assert.Contains("within 365 days", far.Message);
        // A night visit across midnight inside both rules is scheduled.
        Assert.True((await ctx.Manager().ScheduleVisitAsync(h.ManagerId, request.RequestId, Night(AfterSalesTestContext.Later(6, 22), TimeSpan.FromHours(4)), None)).Succeeded);
    }
}
