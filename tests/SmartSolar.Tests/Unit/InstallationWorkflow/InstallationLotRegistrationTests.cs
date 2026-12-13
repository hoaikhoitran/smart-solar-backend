using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartSolar.Api.Controllers;
using SmartSolar.Modules.Catalog.Entities;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Quantity-based handover: a technician confirms the installed count of a contracted catalog product in one entry (a "lot" without serial
/// numbers) instead of typing one serial per panel, while single devices (the inverter) keep their serial. Lots count as units in the
/// contract comparison, are audited, appear in every view and in the handover; no serial number is ever invented. Data is SYNTHETIC.
/// </summary>
public sealed class InstallationLotRegistrationTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The contracted panel (12) and inverter (1) products of the scheduled test project.</summary>
    internal static async Task<(Product Panel, Product Inverter)> ContractedAsync(InstallationWorkflowTestContext ctx, Guid contractId)
    {
        var quotationId = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId)).QuotationId;
        var lines = await ctx.Db.QuotationLines.AsNoTracking().Where(l => l.QuotationId == quotationId && l.ProductId != null).ToListAsync();
        var panelId = lines.Single(l => l.Quantity == 12m).ProductId!.Value;
        var inverterId = lines.Single(l => l.Quantity == 1m).ProductId!.Value;
        var panel = await ctx.Db.Products.AsNoTracking().SingleAsync(p => p.Id == panelId);
        var inverter = await ctx.Db.Products.AsNoTracking().SingleAsync(p => p.Id == inverterId);
        return (panel, inverter);
    }

    /// <summary>
    /// Owner rule 2026-12-08: before the completion report every count-only PANEL / INVERTER lot is replaced by the devices' actual serials. Done the way
    /// a technician does it: the existing removal of the lot (with a reason), then one serial range of the same product, model and position.
    /// </summary>
    internal static async Task SerialiseLotsAsync(InstallationWorkflowTestContext ctx, Guid projectId, Guid technician)
    {
        var lots = await ctx.Db.InstalledAssets.AsNoTracking()
            .Where(a => a.ProjectId == projectId && a.ServiceRequestId == null && a.SerialNumber == null && (a.AssetType == "PANEL" || a.AssetType == "INVERTER"))
            .ToListAsync();
        foreach (var lot in lots)
        {
            var revision = (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Revision;
            var removed = await ctx.Installations().RemoveAssetAsync(technician, projectId, lot.Id, revision, "Replaced by the devices' serials before completion", None);
            Assert.True(removed.Succeeded, removed.Message);
            var registered = await ctx.Installations().RegisterSerialBatchAsync(technician, projectId, new SerialBatchInput(lot.AssetType, lot.ProductId, lot.Manufacturer,
                lot.Model, null, new SerialRangeInput($"S{Guid.NewGuid():N}"[..10], "001", lot.Quantity.ToString("000")), lot.PositionCode), None);
            Assert.True(registered.Succeeded, registered.Message);
        }
    }

    /// <summary>
    /// Completion under the owner's serial rule (2026-12-08): the report is first refused while lots remain (asserted), the lots are replaced by serials of the
    /// same contracted products, which still match the signed contract (2026-12-14: there is no substitution approval), then the report succeeds.
    /// <paramref name="managerUserId"/> is unused since the approval was removed; kept so the callers read unchanged.
    /// </summary>
    internal static async Task<OperationResult<InstallationTechnicianView>> CompleteWithSerialsAsync(InstallationWorkflowTestContext ctx, Guid projectId, Guid technician,
        Guid managerUserId, string report)
    {
        Assert.Equal(InstallationErrorCodes.SerialsRequired, (await ctx.Installations().ReportCompletionAsync(technician, projectId, report, null, None)).ErrorCode);
        await SerialiseLotsAsync(ctx, projectId, technician);
        var staff = (await ctx.Installations().GetForManagerAsync(projectId, None)).Value!;
        Assert.NotEqual(EquipmentComparisonStatuses.Mismatch, staff.Equipment?.Status);
        var completed = await ctx.Installations().ReportCompletionAsync(technician, projectId, report, null, None);
        Assert.True(completed.Succeeded, completed.Message);
        return completed;
    }

    /// <summary>
    /// The database shape of an installation registered by count BEFORE the 2026-12-08 serial rule: its serialised panel rows (unreferenced so far) are
    /// stored as one count-only lot of the same product, model, position, registration and warranty facts. Returns the lot id.
    /// </summary>
    internal static async Task<Guid> ToHistoricalPanelLotAsync(SmartSolar.Infrastructure.Persistence.AppDbContext db, Guid projectId)
    {
        var panels = await db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == projectId && a.AssetType == "PANEL" && a.ServiceRequestId == null).ToListAsync();
        var first = panels[0];
        db.InstalledAssets.RemoveRange(panels.Select(p => new InstalledAsset { Id = p.Id }));
        var lot = new InstalledAsset
        {
            Id = Guid.NewGuid(), ProjectId = projectId, AssetType = "PANEL", ProductId = first.ProductId, Manufacturer = first.Manufacturer, Model = first.Model,
            SerialNumber = null, Quantity = panels.Count, PositionCode = first.PositionCode, RegisteredByUserId = first.RegisteredByUserId, RegisteredAt = first.RegisteredAt,
            WarrantyMonths = first.WarrantyMonths, WarrantySource = first.WarrantySource, WarrantyStartsAt = first.WarrantyStartsAt, WarrantyEndsAt = first.WarrantyEndsAt,
        };
        db.InstalledAssets.Add(lot);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return lot.Id;
    }

    internal static AssetInput Lot(Product product, string type, int quantity, string? position = null)
        => new(type, product.Id, product.Brand, product.Model ?? "Model", null, position, null, quantity);

    internal static AssetInput Serialised(Product product, string type, string serial)
        => new(type, product.Id, product.Brand, product.Model ?? "Model", serial, null, null);

    private static async Task<(InstallationWorkflowTestContext Ctx, Paid Paid, Guid ProjectId, Guid ContractId, Guid Tech, Guid Other)> StartedAsync()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        var (paid, project, tech, other) = await ScheduledAsync(ctx);
        await StartAsync(ctx, project.ProjectId, tech);
        await AddCompletionEvidenceAsync(ctx, project.ProjectId, tech);
        return (ctx, paid, project.ProjectId, project.ContractId, tech, other);
    }

    [Fact]
    public async Task One_lot_confirms_the_contracted_panels_the_inverter_keeps_its_serial_and_the_handover_lists_both()
    {
        var (ctx, paid, projectId, contractId, tech, _) = await StartedAsync();
        await using var _ = ctx;
        var installs = ctx.Installations();
        var (panel, inverter) = await ContractedAsync(ctx, contractId);

        var registered = await installs.RegisterAssetsAsync(tech, projectId, [Lot(panel, "PANEL", 12, "Roof A"), Serialised(inverter, "INVERTER", "HW-LOT-INV-01")], None);

        Assert.True(registered.Succeeded, registered.Message);
        var view = registered.Value!;
        var lot = Assert.Single(view.Assets, a => a.AssetType == "PANEL");
        Assert.Equal((12, (string?)null, (Guid?)panel.Id, "Roof A", panel.WarrantyMonth), (lot.Quantity, lot.SerialNumber, lot.ProductId, lot.PositionCode, lot.WarrantyMonths));
        Assert.NotNull(lot.RegisteredAt);
        var single = Assert.Single(view.Assets, a => a.AssetType == "INVERTER");
        Assert.Equal((1, "HW-LOT-INV-01"), (single.Quantity, single.SerialNumber));
        // 12 units by count + 1 serialised unit = exactly the accepted quotation: no substitution to approve.
        Assert.Equal(EquipmentComparisonStatuses.Matches, view.Equipment!.Status);
        Assert.True(view.RequiresPanelAndInverterAssets);
        // History: one audited registration naming the counts and telling lots from serials; the stored lot carries no serial.
        var audit = Assert.Single(await ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.ProjectId == projectId && e.EventType == InstallationEventTypes.AssetsRegistered).ToListAsync());
        Assert.Equal("13 units in 2 entries: PANEL ×12 (12 by count), INVERTER ×1 (1 serial)", audit.Detail);
        Assert.Equal(tech, audit.ActorUserId);
        var stored = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.ProjectId == projectId && a.AssetType == "PANEL");
        Assert.Equal((12, (string?)null, InstalledAssetStatuses.Active), (stored.Quantity, stored.SerialNumber, stored.Status));

        // Owner rule 2026-12-08: the lot is temporary — the completion is refused until the 12 panels carry their actual serials.
        var refused = await installs.ReportCompletionAsync(tech, projectId, "All 12 panels and the inverter installed and commissioned.", null, None);
        Assert.Equal(InstallationErrorCodes.SerialsRequired, refused.ErrorCode);
        Assert.Contains(stored.Id.ToString(), JsonSerializer.Serialize(refused.Details));
        await SerialiseLotsAsync(ctx, projectId, tech);
        Assert.True((await installs.ReportCompletionAsync(tech, projectId, "All 12 panels and the inverter installed and commissioned.", null, None)).Succeeded);
        var accepted = await InternalAcceptance.AcceptAsync(ctx, projectId, paid.ManagerId);
        Assert.True(accepted.Succeeded, accepted.Message);
        var handover = (await installs.GetHandoverAsync(paid.CustomerId, false, projectId, None)).Value!;
        var handedPanels = handover.Assets.Where(a => a.AssetType == "PANEL").ToList();
        Assert.Equal(12, handedPanels.Count);
        Assert.All(handedPanels, p => Assert.Equal((1, panel.WarrantyMonth), (p.Quantity, p.WarrantyMonths)));
        Assert.All(handedPanels, p => Assert.NotNull(p.SerialNumber));
        Assert.Equal(1, Assert.Single(handover.Assets, a => a.AssetType == "INVERTER").Quantity);
        var customer = (await installs.GetForCustomerAsync(paid.CustomerId, projectId, None)).Value!;
        Assert.Equal(13, customer.Assets.Sum(a => a.Quantity));
    }

    [Fact]
    public async Task Quantity_entries_are_validated_and_never_mixed_with_serial_numbers()
    {
        var (ctx, _, projectId, contractId, tech, _) = await StartedAsync();
        await using var _ = ctx;
        var installs = ctx.Installations();
        var (panel, _) = await ContractedAsync(ctx, contractId);
        static string Keys(OperationResult<InstallationTechnicianView> result) => string.Join(",", JsonSerializer.Deserialize<Dictionary<string, string[]>>(JsonSerializer.Serialize(result.Details))!.Keys);

        var noProduct = await installs.RegisterAssetsAsync(tech, projectId, [new AssetInput("BATTERY", null, "BYD", "LVS 4.0", null, null, null, 2)], None);
        var missingQuantity = await installs.RegisterAssetsAsync(tech, projectId, [new AssetInput("PANEL", panel.Id, "Jinko", "Tiger Neo", null, null, null, null)], None);
        var zero = await installs.RegisterAssetsAsync(tech, projectId, [Lot(panel, "PANEL", 0)], None);
        var tooMany = await installs.RegisterAssetsAsync(tech, projectId, [Lot(panel, "PANEL", InstallationLimits.MaxLotQuantity + 1)], None);
        var serialWithQuantity = await installs.RegisterAssetsAsync(tech, projectId, [Serialised(panel, "PANEL", "JK-Q-1") with { Quantity = 2 }], None);
        var serialWithOne = await installs.RegisterAssetsAsync(tech, projectId, [Serialised(panel, "PANEL", "JK-Q-1") with { Quantity = 1 }], None);

        foreach (var invalid in new[] { noProduct, missingQuantity, zero, tooMany, serialWithQuantity })
        {
            Assert.Equal(InstallationErrorCodes.AssetQuantityInvalid, invalid.ErrorCode);
            Assert.Equal(400, OperationResultControllerBase.StatusFor(invalid.ErrorCode!));
        }
        Assert.Equal("assets[0].productId", Keys(noProduct));
        Assert.Equal("assets[0].quantity", Keys(missingQuantity));
        Assert.Equal("assets[0].quantity", Keys(zero));
        Assert.Equal("assets[0].quantity", Keys(tooMany));
        Assert.Equal("assets[0].quantity", Keys(serialWithQuantity));
        Assert.True(serialWithOne.Succeeded, serialWithOne.Message);
        Assert.Equal(1, Assert.Single(serialWithOne.Value!.Assets).Quantity);
        Assert.Equal(1, await ctx.Db.InstalledAssets.CountAsync(a => a.ProjectId == projectId));
        // No serial number was invented for a lot and lots do not collide with each other.
        Assert.True((await installs.RegisterAssetsAsync(tech, projectId, [Lot(panel, "PANEL", 5), Lot(panel, "PANEL", 6)], None)).Succeeded);
        Assert.Equal(2, await ctx.Db.InstalledAssets.CountAsync(a => a.ProjectId == projectId && a.SerialNumber == null));
    }

    [Fact]
    public async Task A_short_lot_differs_from_the_contract_until_the_remaining_units_are_confirmed_by_count_or_serial()
    {
        var (ctx, paid, projectId, contractId, tech, _) = await StartedAsync();
        await using var _ = ctx;
        var installs = ctx.Installations();
        var (panel, inverter) = await ContractedAsync(ctx, contractId);

        // 11 of 12 panels confirmed: the comparison shows the shortfall in units and the report is blocked exactly as for serialised assets.
        var registered = (await installs.RegisterAssetsAsync(tech, projectId, [Lot(panel, "PANEL", 11), Serialised(inverter, "INVERTER", "HW-SHORT-01")], None)).Value!;
        Assert.Equal(EquipmentComparisonStatuses.Mismatch, registered.Equipment!.Status);
        var difference = Assert.Single(registered.Equipment.Differences);
        Assert.Equal((panel.Id, 12m, 11), (difference.ProductId, difference.ContractedQuantity, difference.InstalledQuantity));
        var blocked = await installs.ReportCompletionAsync(tech, projectId, "Installed", null, None);
        Assert.Equal(InstallationErrorCodes.ContractedEquipmentMismatch, blocked.ErrorCode);
        Assert.Contains("\"InstalledQuantity\":11", JsonSerializer.Serialize(blocked.Details));

        // Registering the last contracted panel (here with its serial) makes the count match; no approval exists or is needed.
        var completed = (await installs.RegisterAssetsAsync(tech, projectId, [Serialised(panel, "PANEL", "JK-LAST-12")], None)).Value!;
        Assert.Equal(EquipmentComparisonStatuses.Matches, completed.Equipment!.Status);
        Assert.Equal(12, completed.Assets.Where(a => a.AssetType == "PANEL").Sum(a => a.Quantity));
        Assert.False(await ctx.Db.EquipmentSubstitutions.AnyAsync(s => s.ProjectId == projectId));
        // Owner rule 2026-12-08: the 11 units confirmed by count still need their serials before the completion.
        Assert.Equal(InstallationErrorCodes.SerialsRequired, (await installs.ReportCompletionAsync(tech, projectId, "Installed", null, None)).ErrorCode);
        await SerialiseLotsAsync(ctx, projectId, tech);
        Assert.True((await installs.ReportCompletionAsync(tech, projectId, "Installed", null, None)).Succeeded);

        // Too many units (a 13th panel by count) exceed the authorized quantity (owner rule 2026-12-08): refused at registration, nothing stored.
        var ctx2 = InstallationWorkflowTestContext.Create();
        await using var __ = ctx2;
        var (_, project2, tech2, _) = await ScheduledAsync(ctx2);
        await StartAsync(ctx2, project2.ProjectId, tech2);
        var (panel2, inverter2) = await ContractedAsync(ctx2, project2.ContractId);
        var over = await ctx2.Installations().RegisterAssetsAsync(tech2, project2.ProjectId, [Lot(panel2, "PANEL", 13), Serialised(inverter2, "INVERTER", "HW-OVER-01")], None);
        Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded, over.ErrorCode);
        Assert.Contains("contracted 12, already registered 0, requested 13.", System.Text.Json.JsonSerializer.Serialize(over.Details));
        Assert.Equal(0, await ctx2.Db.InstalledAssets.CountAsync(a => a.ProjectId == project2.ProjectId));
    }

    [Fact]
    public async Task Lots_are_registered_only_by_the_accepted_technician_of_a_started_project()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        await using var _ = ctx;
        var (paid, project, tech, other) = await ScheduledAsync(ctx);
        var installs = ctx.Installations();
        var (panel, inverter) = await ContractedAsync(ctx, project.ContractId);
        var entries = new[] { Lot(panel, "PANEL", 12), Serialised(inverter, "INVERTER", "HW-AUTH-01") };

        // Not started yet: the state machine refuses; another technician sees no project at all.
        Assert.Equal(InstallationErrorCodes.InvalidState, (await installs.RegisterAssetsAsync(tech, project.ProjectId, entries, None)).ErrorCode);
        await StartAsync(ctx, project.ProjectId, tech);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await installs.RegisterAssetsAsync(other, project.ProjectId, entries, None)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await installs.RegisterAssetsAsync(paid.CustomerId, project.ProjectId, entries, None)).ErrorCode);
        Assert.Equal(0, await ctx.Db.InstalledAssets.CountAsync(a => a.ProjectId == project.ProjectId));

        Assert.True((await installs.RegisterAssetsAsync(tech, project.ProjectId, entries, None)).Succeeded);
        await AddCompletionEvidenceAsync(ctx, project.ProjectId, tech);
        // Owner rule 2026-12-08: the lot is temporary; the completion needs the panels' serials.
        Assert.Equal(InstallationErrorCodes.SerialsRequired, (await installs.ReportCompletionAsync(tech, project.ProjectId, "Done", null, None)).ErrorCode);
        await SerialiseLotsAsync(ctx, project.ProjectId, tech);
        Assert.True((await installs.ReportCompletionAsync(tech, project.ProjectId, "Done", null, None)).Succeeded);
        // Waiting for the customer: no more registrations (the report is what the customer judges).
        Assert.Equal(InstallationErrorCodes.InvalidState, (await installs.RegisterAssetsAsync(tech, project.ProjectId, [Lot(panel, "PANEL", 1)], None)).ErrorCode);
    }

    [Fact]
    public async Task The_completion_report_names_the_missing_equipment_types_and_the_view_tells_the_client_whether_they_are_required()
    {
        var (ctx, _, projectId, contractId, tech, _) = await StartedAsync();
        await using var _ = ctx;
        var installs = ctx.Installations();
        var (panel, inverter) = await ContractedAsync(ctx, contractId);

        // A contract with signed catalog equipment: nothing installed is a difference from the contract for every contracted product (installed 0).
        var unsigned = await installs.ReportCompletionAsync(tech, projectId, "Done", null, None);
        Assert.Equal(InstallationErrorCodes.ContractedEquipmentMismatch, unsigned.ErrorCode);
        var details = JsonSerializer.Serialize(unsigned.Details);
        Assert.Contains(panel.Id.ToString(), details);
        Assert.Contains(inverter.Id.ToString(), details);

        // A historical contract without catalog equipment lines: the generic rule names the missing types (nothing else can be validated).
        await HistoricalContract.WithoutCatalogEquipmentAsync(ctx, contractId);
        var nothing = await installs.ReportCompletionAsync(tech, projectId, "Done", null, None);
        Assert.Equal(InstallationErrorCodes.AssetsRequired, nothing.ErrorCode);
        Assert.Equal(409, OperationResultControllerBase.StatusFor(nothing.ErrorCode!));
        Assert.Contains("\"missing\":[\"PANEL\",\"INVERTER\"]", JsonSerializer.Serialize(nothing.Details));

        Assert.True((await installs.RegisterAssetsAsync(tech, projectId, [Lot(panel, "PANEL", 12)], None)).Succeeded);
        var noInverter = await installs.ReportCompletionAsync(tech, projectId, "Done", null, None);
        Assert.Equal(InstallationErrorCodes.AssetsRequired, noInverter.ErrorCode);
        Assert.Contains("\"missing\":[\"INVERTER\"]", JsonSerializer.Serialize(noInverter.Details));
        Assert.True((await installs.GetForTechnicianAsync(tech, projectId, None)).Value!.RequiresPanelAndInverterAssets);

        // The requirement is a configuration: switched off, the view says so and the report proceeds to the next rule (the lot still needs serials).
        ctx.InstallationOptions.RequirePanelAndInverterAssets = false;
        var relaxed = ctx.Installations();
        Assert.False((await relaxed.GetForTechnicianAsync(tech, projectId, None)).Value!.RequiresPanelAndInverterAssets);
        Assert.Equal(InstallationErrorCodes.SerialsRequired, (await relaxed.ReportCompletionAsync(tech, projectId, "Done", null, None)).ErrorCode);
    }
}
