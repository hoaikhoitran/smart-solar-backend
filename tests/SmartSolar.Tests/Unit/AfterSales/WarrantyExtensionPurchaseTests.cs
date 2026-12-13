using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// Warranty extension (2026-12-12): a per-panel package bought on its own after handover, one panel per order, for a serialised panel whose catalog
/// manufacturer warranty is still running; 100 % upfront at the unit price; the term starts when that panel's original warranty ends. Eligibility, quantity,
/// payment, activation, overlap and invalid states.
/// </summary>
public sealed class WarrantyExtensionPurchaseTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const decimal UnitPrice = 200_000m;

    private static PackageInput Package(int months = 12, string pricing = "PER_PANEL", bool active = true)
        => new(ServicePackageKinds.WarrantyExtension, "Panel warranty +12", "Extends the manufacturer warranty of a panel", UnitPrice, months, null, null, null, null,
            active, null, pricing);

    private static async Task<(AfterSalesTestContext Ctx, HandedOver H, ServicePackage Package, List<InstalledAsset> Eligible)> ReadyAsync()
    {
        var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var created = await ctx.Packages().CreatePackageAsync(h.AdminId, Package(), None);
        Assert.True(created.Succeeded, created.Message);
        var package = await ctx.Db.ServicePackages.AsNoTracking().SingleAsync(p => p.Id == created.Value!.PackageId);
        var now = ctx.Clock.GetUtcNow();
        // Serialised panels registered from a catalog product with a manufacturer warranty (the fixture's synthetic products have none): 10 years from now.
        var start = now.AddDays(-30);
        var end = now.AddYears(10);
        await ctx.Db.InstalledAssets.Where(a => a.ProjectId == h.ProjectId && a.AssetType == AssetTypes.Panel && a.SerialNumber != null && a.Quantity == 1)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.WarrantySource, EquipmentWarrantySources.CatalogProduct).SetProperty(a => a.WarrantyMonths, (int?)120)
                .SetProperty(a => a.WarrantyStartsAt, (DateTimeOffset?)start).SetProperty(a => a.WarrantyEndsAt, (DateTimeOffset?)end));
        var eligible = (await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == h.ProjectId && a.AssetType == AssetTypes.Panel).ToListAsync())
            .Where(a => PanelCoverageRules.CanExtendWarranty(a, now)).OrderBy(a => a.SerialNumber).ToList();
        Assert.NotEmpty(eligible);
        return (ctx, h, package, eligible);
    }

    private static PurchaseInput Buy(HandedOver h, ServicePackage package, int? quantity = null, IReadOnlyList<AssetUnitsInput>? targets = null,
        bool includeContract = false, Guid? disaster = null, string? method = null)
        => new(h.ContractId, disaster, includeContract, method, quantity, targets, WarrantyExtensionPackageId: package.Id);

    [Fact]
    public async Task The_package_is_priced_per_panel_for_6_12_or_24_months()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var packages = ctx.Packages();

        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await packages.CreatePackageAsync(h.AdminId, Package(months: 18), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await packages.CreatePackageAsync(h.AdminId, Package(pricing: "PER_INSTALLATION_LEGACY"), None)).ErrorCode);
        foreach (var months in new[] { 6, 12, 24 })
            Assert.True((await packages.CreatePackageAsync(h.AdminId, Package(months), None)).Succeeded);
    }

    [Fact]
    public async Task It_is_bought_alone_never_with_the_contract_another_package_or_an_inactive_package()
    {
        var (ctx, h, package, eligible) = await ReadyAsync();
        await using var _ = ctx;
        var shield = await SmartSolar.Tests.Unit.InstallationWorkflow.PerPanelServicePackageTests.PerPanelPackageAsync(ctx, h.AdminId, ServicePackageKinds.DisasterProtection, 700_000m);
        var packages = ctx.Packages();
        IReadOnlyList<AssetUnitsInput> one = [new AssetUnitsInput(eligible[0].Id, 1)];

        Assert.False((await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: one, includeContract: true), None)).Succeeded);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: one, disaster: shield.Id), None)).ErrorCode);
        await ctx.Db.ServicePackages.Where(p => p.Id == package.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false));
        Assert.Equal(AfterSalesErrorCodes.PackageInactive, (await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: one), None)).ErrorCode);
        Assert.Equal(0, await ctx.Db.ServiceSubscriptions.CountAsync(s => s.Kind == ServicePackageKinds.WarrantyExtension));
        Assert.Equal(0, await ctx.Db.PaymentAttempts.CountAsync(a => a.ContractId == null));
    }

    [Fact]
    public async Task One_panel_per_order_is_priced_at_the_unit_price_and_invalid_selections_are_refused()
    {
        var (ctx, h, package, eligible) = await ReadyAsync();
        await using var _ = ctx;
        var packages = ctx.Packages();

        // Several panels in one order (the default "every eligible panel" or two named panels) are refused before any checkout exists.
        if (eligible.Count > 1)
        {
            Assert.Equal(AfterSalesErrorCodes.PanelSelectionInvalid, (await packages.PurchaseAsync(h.CustomerId, Buy(h, package), None)).ErrorCode);
            Assert.Equal(AfterSalesErrorCodes.PanelSelectionInvalid, (await packages.PurchaseAsync(h.CustomerId,
                Buy(h, package, targets: [new AssetUnitsInput(eligible[0].Id, 1), new AssetUnitsInput(eligible[1].Id, 1)]), None)).ErrorCode);
        }
        // A quantity that does not match the named panel, a panel that is not installed here, and more than one unit of a serialised panel are refused.
        Assert.Equal(AfterSalesErrorCodes.PanelSelectionInvalid, (await packages.PurchaseAsync(h.CustomerId,
            Buy(h, package, quantity: 2, targets: [new AssetUnitsInput(eligible[0].Id, 1)]), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.PanelSelectionInvalid, (await packages.PurchaseAsync(h.CustomerId,
            Buy(h, package, targets: [new AssetUnitsInput(Guid.NewGuid(), 1)]), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.PanelSelectionInvalid, (await packages.PurchaseAsync(h.CustomerId,
            Buy(h, package, targets: [new AssetUnitsInput(eligible[0].Id, 2)]), None)).ErrorCode);
        Assert.Equal(0, await ctx.Db.ServiceSubscriptions.CountAsync(s => s.Kind == ServicePackageKinds.WarrantyExtension));

        var bought = await packages.PurchaseAsync(h.CustomerId, Buy(h, package, quantity: 1, targets: [new AssetUnitsInput(eligible[0].Id, 1)]), None);
        Assert.True(bought.Succeeded, bought.Message);
        var subscription = await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == bought.Value!.SubscriptionIds[0]);
        Assert.Equal((CoverageScopes.Panel, 1, UnitPrice, UnitPrice, SubscriptionStatuses.AwaitingPayment),
            (subscription.CoverageScope, subscription.CoveredUnits!.Value, subscription.UnitPrice!.Value, subscription.Price, subscription.Status));
        Assert.Equal(UnitPrice, bought.Value!.Checkout.Amount);
        Assert.Equal(eligible[0].Id, (await ctx.Db.ServiceCoverageAllocations.AsNoTracking().SingleAsync(a => a.SubscriptionId == subscription.Id)).InstalledAssetId);
    }

    [Fact]
    public async Task Once_paid_the_term_starts_when_the_original_warranty_ends_and_the_panel_cannot_be_extended_twice()
    {
        var (ctx, h, package, eligible) = await ReadyAsync();
        await using var _ = ctx;
        var packages = ctx.Packages();
        IReadOnlyList<AssetUnitsInput> one = [new AssetUnitsInput(eligible[0].Id, 1)];
        var bought = await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: one), None);
        Assert.True(bought.Succeeded, bought.Message);

        // While the first checkout is open, a second order of the same panel is refused (one checkout, one reservation).
        Assert.False((await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: one), None)).Succeeded);

        await ctx.PayAsync(bought.Value!.Checkout);
        var paid = await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == bought.Value.SubscriptionIds[0]);
        var originalEnd = eligible[0].WarrantyEndsAt!.Value;
        Assert.Equal(SubscriptionStatuses.Paid, paid.Status);   // not in force while the manufacturer warranty runs
        Assert.Equal(originalEnd, paid.StartsAt);
        Assert.Equal(AfterSalesRules.AddMonths(originalEnd, 12, ctx.Installation.Scheduling.Calendar.TimeZone), paid.EndsAt);
        Assert.Equal(PaymentStatuses.Paid, (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == bought.Value.Checkout.PaymentAttemptId)).Status);

        // Overlap: the extended panel cannot be extended again; another eligible panel still can.
        var again = await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: one), None);
        Assert.Contains(again.ErrorCode, new[] { AfterSalesErrorCodes.TermOverlap, AfterSalesErrorCodes.PanelSelectionInvalid });
        if (eligible.Count > 1)
            Assert.True((await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: [new AssetUnitsInput(eligible[1].Id, 1)]), None)).Succeeded);
        Assert.Equal(1, await ctx.Db.ServiceSubscriptions.CountAsync(s => s.Kind == ServicePackageKinds.WarrantyExtension && s.Status == SubscriptionStatuses.Paid));
    }

    [Fact]
    public async Task A_panel_without_a_running_manufacturer_warranty_is_not_eligible_and_each_order_starts_at_its_own_panels_end()
    {
        var (ctx, h, package, eligible) = await ReadyAsync();
        await using var _ = ctx;
        var packages = ctx.Packages();
        var now = ctx.Clock.GetUtcNow();

        // An expired manufacturer warranty: the panel is not eligible.
        await ctx.Db.InstalledAssets.Where(a => a.Id == eligible[0].Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.WarrantyEndsAt, now.AddDays(-1)));
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await packages.PurchaseAsync(h.CustomerId,
            Buy(h, package, targets: [new AssetUnitsInput(eligible[0].Id, 1)]), None)).ErrorCode);
        if (eligible.Count < 2) return;

        // A panel whose warranty ends later: its own order starts at its own end.
        var later = eligible[1].WarrantyEndsAt!.Value.AddDays(30);
        await ctx.Db.InstalledAssets.Where(a => a.Id == eligible[1].Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.WarrantyEndsAt, later));
        var single = await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: [new AssetUnitsInput(eligible[1].Id, 1)]), None);
        Assert.True(single.Succeeded, single.Message);
        await ctx.PayAsync(single.Value!.Checkout);
        Assert.Equal(later, (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == single.Value.SubscriptionIds[0])).StartsAt);
    }
}
