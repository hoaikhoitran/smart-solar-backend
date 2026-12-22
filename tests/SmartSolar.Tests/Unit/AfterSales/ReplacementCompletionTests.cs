using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;
using static SmartSolar.Tests.Unit.AfterSales.OnSiteReplacementPurchaseTests;
using static SmartSolar.Tests.Unit.AfterSales.OffSiteRepairTests;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// A structured warranty REPLACEMENT item is done only once its device is replaced (2026-12-22, production BD003: a warranty replacement completed and
/// accepted while the damaged original stayed ACTIVE and no replacement device was ever registered).
/// </summary>
public sealed class ReplacementCompletionTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>
    /// BD003's shape: during a paid maintenance visit the technician finds damaged panels, the automatic entitlement covers their replacement under the
    /// installation warranty (labor payable, already settled) and authorizes it, and the damage is recorded.
    /// </summary>
    internal static async Task<Visit> WarrantyReplacementAsync(AfterSalesTestContext ctx, int damaged = 1)
    {
        var v = await MaintenanceVisitAsync(ctx, damaged, ItemCoverages.InstallationWarranty);
        foreach (var id in v.DamageItems)
        {
            var item = await ctx.Db.ServiceItems.SingleAsync(i => i.Id == id);
            (item.Status, item.RepairMethodApprovedAt, item.ChargeableRemedies) = (ItemStatuses.Authorized, ctx.Clock.GetUtcNow(), "LABOR");
        }
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        for (var i = 0; i < damaged; i++)
            Assert.True((await ctx.OnSite().RecordDamageAsync(v.H.TechnicianId, v.VisitId, Damage(v, i), None)).Succeeded);
        return v;
    }

    internal static List<ItemResultInput> Results(Visit v, params Guid[] damageItems)
        => v.WorkItems.Select(i => new ItemResultInput(i, "done", null)).Concat(damageItems.Select(i => new ItemResultInput(i, "hoàn thành", null))).ToList();

    /// <summary>A free replacement: the original's catalog product (manufacturer and model come from the catalog).</summary>
    internal static ReplacementInput Swap(Visit v, int index, string serial) => new(v.Panels[index].Id, null, null, serial, null);

    internal sealed record State(string RequestStatus, string? Outcome, string ItemStatus, string? WorkResult, string VisitStatus, string AssetStatus,
        bool Damaged, int Replacements);

    internal static async Task<State> StateAsync(AfterSalesTestContext ctx, Visit v, int index = 0)
    {
        var request = await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == v.RequestId);
        var item = await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == v.DamageItems[index]);
        var visit = await ctx.Db.ServiceVisits.AsNoTracking().SingleAsync(x => x.Id == v.VisitId);
        var asset = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == v.Panels[index].Id);
        return new State(request.Status, request.Outcome, item.Status, item.WorkResult, visit.Status, asset.Status, asset.NonOperationalSince is not null,
            await ctx.Db.InstalledAssets.CountAsync(a => a.ReplacesAssetId == asset.Id));
    }

    [Fact]
    public async Task A_warranty_replacement_item_is_never_done_without_a_replacement_device_and_the_refusal_changes_nothing()
    {
        await using var ctx = Create();
        var v = await WarrantyReplacementAsync(ctx);
        var before = await StateAsync(ctx, v);
        var maintenanceItems = await ctx.Db.ServiceItems.AsNoTracking().Where(i => v.WorkItems.Contains(i.Id)).Select(i => i.Status).ToListAsync();

        var reported = await ctx.Technician().ReportWorkAsync(v.H.TechnicianId, v.VisitId, "hoàn thành", Results(v, v.DamageItems[0]), [], null, None);

        Assert.Equal(AfterSalesErrorCodes.ReplacementDeviceRequired, reported.ErrorCode);
        var missing = Assert.Single(Assert.IsType<List<TechnicianServiceHandlers.MissingReplacementDevice>>(reported.Details!.GetType().GetProperty("items")!.GetValue(reported.Details)));
        Assert.Equal(new TechnicianServiceHandlers.MissingReplacementDevice(v.DamageItems[0], v.Panels[0].Id, v.Panels[0].SerialNumber), missing);
        Assert.Equal(before, await StateAsync(ctx, v));
        Assert.Equal((ItemStatuses.Authorized, VisitStatuses.InProgress, InstalledAssetStatuses.Active, true, 0),
            (before.ItemStatus, before.VisitStatus, before.AssetStatus, before.Damaged, before.Replacements));
        Assert.Equal(maintenanceItems, await ctx.Db.ServiceItems.AsNoTracking().Where(i => v.WorkItems.Contains(i.Id)).Select(i => i.Status).ToListAsync());
        // Nothing to accept: the request never reached the customer's acceptance.
        Assert.False((await ctx.Customer().DecideCompletionAsync(v.H.CustomerId, v.RequestId, true, null, null, None)).Succeeded);
        Assert.Equal(before, await StateAsync(ctx, v));
    }

    [Fact]
    public async Task A_warranty_replacement_with_its_device_completes_and_the_original_is_replaced_at_acceptance()
    {
        await using var ctx = Create();
        var v = await WarrantyReplacementAsync(ctx);
        var original = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == v.Panels[0].Id);

        var reported = await ctx.Technician().ReportWorkAsync(v.H.TechnicianId, v.VisitId, "hoàn thành", Results(v, v.DamageItems[0]),
            [Swap(v, 0, "PNL-WARRANTY-NEW-1")], null, None);

        Assert.True(reported.Succeeded, reported.ErrorCode + " " + reported.Message);
        var replacement = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.ReplacesAssetId == original.Id);
        Assert.Equal((InstalledAssetStatuses.PendingAcceptance, v.RequestId, ReplacementFundings.Warranty, original.ProductId, original.WarrantyEndsAt),
            (replacement.Status, replacement.ServiceRequestId, replacement.ReplacementFunding, replacement.ProductId, replacement.WarrantyEndsAt));
        // The catalog's brand as written ("Jinko"); the installation registered it upper-cased ("JINKO").
        Assert.Equal(original.Manufacturer, replacement.Manufacturer, ignoreCase: true);
        Assert.Equal(new State(ServiceRequestStatuses.PendingCustomerAcceptance, ServiceOutcomes.MaintenanceDone, ItemStatuses.Done, "hoàn thành", VisitStatuses.Reported,
            InstalledAssetStatuses.Active, true, 1), await StateAsync(ctx, v));

        Assert.True((await ctx.Customer().DecideCompletionAsync(v.H.CustomerId, v.RequestId, true, null, null, None)).Succeeded);
        Assert.Equal((ServiceRequestStatuses.Completed, InstalledAssetStatuses.Replaced), ((await StateAsync(ctx, v)).RequestStatus, (await StateAsync(ctx, v)).AssetStatus));
        Assert.Equal(InstalledAssetStatuses.Active, (await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == replacement.Id)).Status);
    }

    [Fact]
    public async Task An_invalid_replacement_device_is_refused_by_the_existing_rules_and_changes_nothing()
    {
        await using var ctx = Create();
        var v = await WarrantyReplacementAsync(ctx);
        var before = await StateAsync(ctx, v);
        var otherProduct = await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == v.Panels[0].ProjectId && a.AssetType != AssetTypes.Panel && a.ProductId != null)
            .Select(a => a.ProductId).FirstAsync();
        var takenSerial = v.Panels.Count > 1 ? v.Panels[1].SerialNumber! : (await ctx.Db.InstalledAssets.AsNoTracking()
            .FirstAsync(a => a.ProjectId == v.Panels[0].ProjectId && a.AssetType == AssetTypes.Panel && a.Id != v.Panels[0].Id && a.SerialNumber != null)).SerialNumber!;

        // A free replacement is the original's own catalog product: another product is incompatible.
        Assert.Equal(AfterSalesErrorCodes.ReplacementProductIncompatible, (await ctx.Technician().ReportWorkAsync(v.H.TechnicianId, v.VisitId, "hoàn thành",
            Results(v, v.DamageItems[0]), [Swap(v, 0, "PNL-OTHER-1") with { ProductId = otherProduct }], null, None)).ErrorCode);
        // A serial already registered for another device, whatever its case (the installation stores it upper-cased, the catalog brand is mixed-case).
        foreach (var serial in new[] { takenSerial, takenSerial.ToLowerInvariant() })
            Assert.Equal(AfterSalesErrorCodes.DuplicateSerial, (await ctx.Technician().ReportWorkAsync(v.H.TechnicianId, v.VisitId, "hoàn thành",
                Results(v, v.DamageItems[0]), [Swap(v, 0, serial)], null, None)).ErrorCode);
        // A swap of an unknown device, or of another device of this installation, does not replace this item's device.
        foreach (var other in new[] { Guid.NewGuid(), v.H.InverterId })
            Assert.Equal(AfterSalesErrorCodes.ReplacementDeviceRequired, (await ctx.Technician().ReportWorkAsync(v.H.TechnicianId, v.VisitId, "hoàn thành",
                Results(v, v.DamageItems[0]), [Swap(v, 0, "PNL-NEW-X") with { ReplacedAssetId = other }], null, None)).ErrorCode);
        // With its own device, an extra swap of a device without an approved replacement item is still refused (the existing rule).
        Assert.Equal(AfterSalesErrorCodes.RepairMethodNotApproved, (await ctx.Technician().ReportWorkAsync(v.H.TechnicianId, v.VisitId, "hoàn thành",
            Results(v, v.DamageItems[0]), [Swap(v, 0, "PNL-NEW-Y"), Swap(v, 0, "INV-NEW-Y") with { ReplacedAssetId = v.H.InverterId }], null, None)).ErrorCode);
        Assert.Equal(before, await StateAsync(ctx, v));
        Assert.Equal(0, await ctx.Db.InstalledAssets.CountAsync(a => a.ServiceRequestId == v.RequestId));
    }

    [Fact]
    public async Task Retries_never_register_a_second_replacement_and_a_rework_completes_with_the_registered_one()
    {
        await using var ctx = Create();
        var v = await WarrantyReplacementAsync(ctx);
        Task<SmartSolar.Modules.Common.Results.OperationResult<TechnicianVisitView>> Report(Guid visit, params ReplacementInput[] swaps)
            => ctx.Technician().ReportWorkAsync(v.H.TechnicianId, visit, "hoàn thành", Results(v, v.DamageItems[0]), swaps, null, None);
        Assert.True((await Report(v.VisitId, Swap(v, 0, "PNL-RETRY-1"))).Succeeded);

        // The same report again (double tap / network retry): the visit is closed, nothing is added.
        Assert.False((await Report(v.VisitId, Swap(v, 0, "PNL-RETRY-1"))).Succeeded);
        Assert.False((await Report(v.VisitId, Swap(v, 0, "PNL-RETRY-2"))).Succeeded);
        Assert.Equal(1, (await StateAsync(ctx, v)).Replacements);

        // The customer disputes the result; on the rework visit the replacement registered by the first report completes the item again.
        Assert.Equal(ServiceRequestStatuses.Disputed, (await ctx.Customer().DecideCompletionAsync(v.H.CustomerId, v.RequestId, false, "Panel loose", null, None)).Value!.Status);
        Assert.Equal(ServiceRequestStatuses.ReworkRequired, (await ctx.Manager().ReviewDisputeAsync(v.H.ManagerId, v.RequestId, true, "Valid complaint", None)).Value!.Status);
        var rework = await ctx.VisitStartedAsync(v.H, v.RequestId, ctx.Clock.GetUtcNow().AddDays(3));
        // A second device for the same original is refused (one unit, its replacement already waits for acceptance).
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await Report(rework, Swap(v, 0, "PNL-RETRY-3"))).ErrorCode);
        var reworked = await Report(rework);
        Assert.True(reworked.Succeeded, reworked.ErrorCode + " " + reworked.Message);
        Assert.Equal(1, (await StateAsync(ctx, v)).Replacements);
        Assert.True((await ctx.Customer().DecideCompletionAsync(v.H.CustomerId, v.RequestId, true, null, null, None)).Succeeded);
        Assert.Equal((ServiceRequestStatuses.Completed, InstalledAssetStatuses.Replaced, 1),
            ((await StateAsync(ctx, v)).RequestStatus, (await StateAsync(ctx, v)).AssetStatus, (await StateAsync(ctx, v)).Replacements));
    }

    [Fact]
    public async Task Mixed_items_are_refused_together_and_an_item_whose_device_could_not_be_replaced_is_left_for_another_visit()
    {
        await using var ctx = Create();
        var v = await WarrantyReplacementAsync(ctx, damaged: 2);
        var before = (await StateAsync(ctx, v, 0), await StateAsync(ctx, v, 1));

        // Maintenance work + panel 1 with its device + panel 2 without: the whole report is refused, only panel 2 is listed, nothing is done.
        var refused = await ctx.Technician().ReportWorkAsync(v.H.TechnicianId, v.VisitId, "hoàn thành", Results(v, v.DamageItems[0], v.DamageItems[1]),
            [Swap(v, 0, "PNL-MIXED-1")], null, None);
        Assert.Equal(AfterSalesErrorCodes.ReplacementDeviceRequired, refused.ErrorCode);
        Assert.Equal(v.DamageItems[1], Assert.Single((List<TechnicianServiceHandlers.MissingReplacementDevice>)refused.Details!.GetType().GetProperty("items")!.GetValue(refused.Details)!).ItemId);
        Assert.Equal(before, (await StateAsync(ctx, v, 0), await StateAsync(ctx, v, 1)));
        Assert.Equal(0, await ctx.Db.InstalledAssets.CountAsync(a => a.ServiceRequestId == v.RequestId));

        // The replacement panel for panel 2 is not available today: the technician reports the rest and leaves panel 2 out (an unsuccessful item is
        // never reported as done). The request goes back to READY_FOR_WORK for another visit; it is not offered for acceptance.
        var reported = await ctx.Technician().ReportWorkAsync(v.H.TechnicianId, v.VisitId, "hoàn thành; tấm 2 chưa có hàng thay", Results(v, v.DamageItems[0]),
            [Swap(v, 0, "PNL-MIXED-1")], null, None);
        Assert.True(reported.Succeeded, reported.ErrorCode + " " + reported.Message);
        var (first, second) = (await StateAsync(ctx, v, 0), await StateAsync(ctx, v, 1));
        Assert.Equal((ServiceRequestStatuses.ReadyForWork, ItemStatuses.Done, 1), (first.RequestStatus, first.ItemStatus, first.Replacements));
        Assert.Equal((ItemStatuses.Authorized, InstalledAssetStatuses.Active, true, 0), (second.ItemStatus, second.AssetStatus, second.Damaged, second.Replacements));
        Assert.True(await ctx.Db.ServiceItems.AsNoTracking().Where(i => v.WorkItems.Contains(i.Id)).AllAsync(i => i.Status == ItemStatuses.Done));
    }

    /// <summary>An off-site warranty repair whose item is a structured REPLACEMENT (approved), with the device recorded damaged, picked up and acknowledged.</summary>
    private static async Task<(OffSite O, PickupReceiptView Receipt)> OffSiteReplacementAsync(AfterSalesTestContext ctx)
    {
        var o = await RepairVisitAsync(ctx);
        await DiagnoseAsync(ctx, o.ItemIds[0], RepairMethods.Replacement, ItemCoverages.InstallationWarranty);
        await ctx.Db.ServiceItems.Where(i => i.Id == o.ItemIds[0]).ExecuteUpdateAsync(u => u.SetProperty(i => i.RepairMethodApprovedAt, ctx.Clock.GetUtcNow()));
        await ctx.Db.InstalledAssets.Where(a => a.Id == o.Devices[0].Id).ExecuteUpdateAsync(u => u
            .SetProperty(a => a.NonOperationalSince, ctx.Clock.GetUtcNow()).SetProperty(a => a.NonOperationalReason, "Hot spots, cells damaged"));
        return (o, await PickedUpAsync(ctx, o));
    }

    [Fact]
    public async Task An_off_site_manufacturer_replacement_registered_at_the_return_completes_the_item_without_a_second_device()
    {
        await using var ctx = Create();
        var (o, receipt) = await OffSiteReplacementAsync(ctx);
        var pickup = receipt.Items.Single();
        ctx.Clock.Now = Later(15).ToUniversalTime();
        await NotRepairedAsync(ctx, o.H.ManagerId, pickup.PickupItemId);
        var approved = await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, pickup.PickupItemId, new ReplacementApprovalInput("Jinko", "Tiger Neo", "jk900001",
            "550 W mono, same frame", "Manufacturer RMA: cell defect", await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, FilePurposes.ServiceEvidence)), None);
        Assert.True(approved.Succeeded, approved.ErrorCode + " " + approved.Message);
        var visit = await ReinstallationVisitAsync(ctx, o);
        Assert.True((await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, pickup.PickupItemId, await ReturnAsync(ctx, o, "JK900001"), None)).Succeeded);
        Task<SmartSolar.Modules.Common.Results.OperationResult<TechnicianVisitView>> Report(params ReplacementInput[] swaps)
            => ctx.Technician().ReportWorkAsync(o.H.TechnicianId, visit, "Replacement installed", [new ItemResultInput(o.ItemIds[0], "manufacturer replacement installed", null)],
                swaps, null, None);

        // The device is already replaced (registered at the verified return): a second device for it is refused, the report without one completes.
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await Report(new ReplacementInput(o.Devices[0].Id, null, null, "JK900002", null))).ErrorCode);
        var reported = await Report();
        Assert.True(reported.Succeeded, reported.ErrorCode + " " + reported.Message);
        var replacement = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.ReplacesAssetId == o.Devices[0].Id);
        Assert.Equal(("JK900001", InstalledAssetStatuses.PendingAcceptance), (replacement.SerialNumber, replacement.Status));
        Assert.True((await ctx.Customer().DecideCompletionAsync(o.H.CustomerId, o.RequestId, true, null, null, None)).Succeeded);
        Assert.Equal(InstalledAssetStatuses.Replaced, (await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == o.Devices[0].Id)).Status);
    }

    [Fact]
    public async Task A_device_repaired_off_site_after_all_completes_its_replacement_item_and_is_operational_again()
    {
        await using var ctx = Create();
        var (o, receipt) = await OffSiteReplacementAsync(ctx);
        var pickup = receipt.Items.Single();
        ctx.Clock.Now = Later(18).ToUniversalTime();
        Assert.True((await ctx.Pickups().RecordOutcomeAsync(o.H.ManagerId, pickup.PickupItemId, new OffSiteOutcomeInput("repaired", null, "Cells replaced under warranty"), None)).Succeeded);
        var visit = await ReinstallationVisitAsync(ctx, o);
        Assert.True((await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, pickup.PickupItemId, await ReturnAsync(ctx, o, o.Devices[0].SerialNumber!), None)).Succeeded);

        var reported = await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, visit, "Panel reinstalled and tested",
            [new ItemResultInput(o.ItemIds[0], "Reinstalled after manufacturer repair", null)], [], null, None);

        Assert.True(reported.Succeeded, reported.ErrorCode + " " + reported.Message);
        var device = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == o.Devices[0].Id);
        Assert.Equal((InstalledAssetStatuses.Active, (DateTimeOffset?)null), (device.Status, device.NonOperationalSince));
        Assert.Equal(0, await ctx.Db.InstalledAssets.CountAsync(a => a.ReplacesAssetId == device.Id));
    }
}
