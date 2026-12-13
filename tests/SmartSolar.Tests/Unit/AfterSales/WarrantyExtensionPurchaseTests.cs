using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// Warranty extension (2026-12-12/13): a per-panel package bought on its own after handover, exactly one physical panel (one unit) per order, for a
/// serialised panel whose catalog manufacturer warranty is still running; 100 % upfront at the unit price; the term starts when that panel's original
/// warranty ends. A renewal (renewsSubscriptionId) continues an extension term in force on the same panel from its end. The assigned technician can order
/// it for the customer under the same rules. N/A/B: eligibility, quantity, payment, activation, overlap, renewal timing and invalid states.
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
        bool includeContract = false, Guid? disaster = null, string? method = null, Guid? renews = null)
        => new(h.ContractId, disaster, includeContract, method, quantity, targets, renews, WarrantyExtensionPackageId: package.Id);

    /// <summary>A paid extension term on one panel (Paid; starts when the panel's manufacturer warranty ends).</summary>
    private static async Task<ServiceSubscription> PaidTermAsync(AfterSalesTestContext ctx, HandedOver h, ServicePackage package, InstalledAsset panel,
        Guid? renews = null)
    {
        var bought = await ctx.Packages().PurchaseAsync(h.CustomerId, Buy(h, package, targets: renews is null ? [new AssetUnitsInput(panel.Id, 1)] : null, renews: renews), None);
        Assert.True(bought.Succeeded, bought.ErrorCode + " " + bought.Message);
        await ctx.PayAsync(bought.Value!.Checkout);
        return await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == bought.Value.SubscriptionIds[0]);
    }

    private static Task<int> ExtensionTermsAsync(AfterSalesTestContext ctx)
        => ctx.Db.ServiceSubscriptions.CountAsync(s => s.Kind == ServicePackageKinds.WarrantyExtension);

    [Fact]
    public async Task The_package_is_6_12_or_24_months_per_panel_and_is_bought_alone_never_with_the_contract_another_package_or_while_inactive()
    {
        var (ctx, h, package, eligible) = await ReadyAsync();
        await using var _ = ctx;
        var packages = ctx.Packages();
        // Package rules (Admin): B 6 / 12 / 24 months only, priced per panel.
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await packages.CreatePackageAsync(h.AdminId, Package(months: 18), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await packages.CreatePackageAsync(h.AdminId, Package(pricing: "PER_INSTALLATION_LEGACY"), None)).ErrorCode);
        foreach (var months in new[] { 6, 12, 24 })
            Assert.True((await packages.CreatePackageAsync(h.AdminId, Package(months), None)).Succeeded);

        // Order rules: A with the contract payment, with another package, or while inactive — refused before any checkout.
        var shield = await SmartSolar.Tests.Unit.InstallationWorkflow.PerPanelServicePackageTests.PerPanelPackageAsync(ctx, h.AdminId, ServicePackageKinds.DisasterProtection, 700_000m);
        IReadOnlyList<AssetUnitsInput> one = [new AssetUnitsInput(eligible[0].Id, 1)];
        Assert.False((await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: one, includeContract: true), None)).Succeeded);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: one, disaster: shield.Id), None)).ErrorCode);
        await ctx.Db.ServicePackages.Where(p => p.Id == package.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false));
        Assert.Equal(AfterSalesErrorCodes.PackageInactive, (await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: one), None)).ErrorCode);
        Assert.Equal(0, await ExtensionTermsAsync(ctx));
        Assert.Equal(0, await ctx.Db.PaymentAttempts.CountAsync(a => a.ContractId == null));
    }

    [Fact]
    public async Task One_panel_per_order_is_priced_at_the_unit_price_and_the_assigned_technician_orders_it_under_the_same_rules()
    {
        var (ctx, h, package, eligible) = await ReadyAsync();
        await using var _ = ctx;
        var packages = ctx.Packages();
        Assert.True(eligible.Count > 1, "the fixture has several eligible panels");

        // A: several panels in one order (the default "every eligible panel" or two named panels).
        Assert.Equal(AfterSalesErrorCodes.PanelSelectionInvalid, (await packages.PurchaseAsync(h.CustomerId, Buy(h, package), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.PanelSelectionInvalid, (await packages.PurchaseAsync(h.CustomerId,
            Buy(h, package, targets: [new AssetUnitsInput(eligible[0].Id, 1), new AssetUnitsInput(eligible[1].Id, 1)]), None)).ErrorCode);
        // B: 2 units of one serialised panel; A: quantity ≠ units; A: a panel that is not installed here.
        Assert.Equal(AfterSalesErrorCodes.PanelSelectionInvalid, (await packages.PurchaseAsync(h.CustomerId,
            Buy(h, package, targets: [new AssetUnitsInput(eligible[0].Id, 2)]), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.PanelSelectionInvalid, (await packages.PurchaseAsync(h.CustomerId,
            Buy(h, package, quantity: 2, targets: [new AssetUnitsInput(eligible[0].Id, 1)]), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.PanelSelectionInvalid, (await packages.PurchaseAsync(h.CustomerId,
            Buy(h, package, targets: [new AssetUnitsInput(Guid.NewGuid(), 1)]), None)).ErrorCode);
        // Technician on behalf: A two panels; A a technician who does not serve this installation.
        Assert.Equal(AfterSalesErrorCodes.PanelSelectionInvalid, (await packages.PurchaseForCustomerAsync(h.TechnicianId, h.ProjectId,
            Buy(h, package, targets: [new AssetUnitsInput(eligible[0].Id, 1), new AssetUnitsInput(eligible[1].Id, 1)]), None)).ErrorCode);
        var stranger = await ctx.Installation.Scheduling.SeedTechnicianAsync("Unrelated technician", SchedulingTestContext.BinhTan);
        Assert.Equal(AfterSalesErrorCodes.ProjectNotFound, (await packages.PurchaseForCustomerAsync(stranger.Id, h.ProjectId,
            Buy(h, package, targets: [new AssetUnitsInput(eligible[0].Id, 1)]), None)).ErrorCode);
        Assert.Equal(0, await ExtensionTermsAsync(ctx));

        // N/B: exactly one unit of one panel — by the customer, and by the assigned technician for another panel.
        var bought = await packages.PurchaseAsync(h.CustomerId, Buy(h, package, quantity: 1, targets: [new AssetUnitsInput(eligible[0].Id, 1)]), None);
        Assert.True(bought.Succeeded, bought.Message);
        var subscription = await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == bought.Value!.SubscriptionIds[0]);
        Assert.Equal((CoverageScopes.Panel, 1, UnitPrice, UnitPrice, SubscriptionStatuses.AwaitingPayment, (Guid?)null),
            (subscription.CoverageScope, subscription.CoveredUnits!.Value, subscription.UnitPrice!.Value, subscription.Price, subscription.Status, subscription.RenewsSubscriptionId));
        Assert.Equal(UnitPrice, bought.Value!.Checkout.Amount);
        var allocation = await ctx.Db.ServiceCoverageAllocations.AsNoTracking().SingleAsync(a => a.SubscriptionId == subscription.Id);
        Assert.Equal((eligible[0].Id, 1), (allocation.InstalledAssetId, allocation.UnitCount));
        var byTechnician = await packages.PurchaseForCustomerAsync(h.TechnicianId, h.ProjectId, Buy(h, package, targets: [new AssetUnitsInput(eligible[1].Id, 1)]), None);
        Assert.True(byTechnician.Succeeded, byTechnician.ErrorCode + " " + byTechnician.Message);
        Assert.Equal(eligible[1].Id, (await ctx.Db.ServiceCoverageAllocations.AsNoTracking().SingleAsync(a => a.SubscriptionId == byTechnician.Value!.SubscriptionIds[0])).InstalledAssetId);
    }

    [Fact]
    public async Task Activation_starts_at_each_panels_own_warranty_end_and_an_expired_or_already_extended_panel_is_refused()
    {
        var (ctx, h, package, eligible) = await ReadyAsync();
        await using var _ = ctx;
        var packages = ctx.Packages();
        IReadOnlyList<AssetUnitsInput> one = [new AssetUnitsInput(eligible[0].Id, 1)];
        var bought = await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: one), None);
        Assert.True(bought.Succeeded, bought.Message);
        // A: while the first checkout is open, the same panel is reserved.
        Assert.False((await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: one), None)).Succeeded);

        await ctx.PayAsync(bought.Value!.Checkout);
        var paid = await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == bought.Value.SubscriptionIds[0]);
        var originalEnd = eligible[0].WarrantyEndsAt!.Value;
        // B: not in force while the manufacturer warranty runs; it starts exactly at its end and lasts the package's months.
        Assert.Equal((SubscriptionStatuses.Paid, (DateTimeOffset?)originalEnd), (paid.Status, paid.StartsAt));
        Assert.Equal(AfterSalesRules.AddMonths(originalEnd, 12, ctx.Installation.Scheduling.Calendar.TimeZone), paid.EndsAt);
        Assert.Equal(PaymentStatuses.Paid, (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == bought.Value.Checkout.PaymentAttemptId)).Status);
        // A: the extended panel cannot be extended again by a new order (a renewal is the way to continue it).
        Assert.Contains((await packages.PurchaseAsync(h.CustomerId, Buy(h, package, targets: one), None)).ErrorCode,
            new[] { AfterSalesErrorCodes.TermOverlap, AfterSalesErrorCodes.PanelSelectionInvalid });

        // B: another panel whose warranty ends later starts at its own end; A: a panel whose manufacturer warranty already ended is not eligible.
        var later = eligible[1].WarrantyEndsAt!.Value.AddDays(30);
        await ctx.Db.InstalledAssets.Where(a => a.Id == eligible[1].Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.WarrantyEndsAt, later));
        var own = await PaidTermAsync(ctx, h, package, eligible[1]);
        Assert.Equal(later, own.StartsAt);
        if (eligible.Count > 2)
        {
            await ctx.Db.InstalledAssets.Where(a => a.Id == eligible[2].Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.WarrantyEndsAt, ctx.Clock.GetUtcNow().AddDays(-1)));
            Assert.Equal(AfterSalesErrorCodes.InvalidState, (await packages.PurchaseAsync(h.CustomerId,
                Buy(h, package, targets: [new AssetUnitsInput(eligible[2].Id, 1)]), None)).ErrorCode);
        }
        Assert.Equal(2, await ctx.Db.ServiceSubscriptions.CountAsync(s => s.Kind == ServicePackageKinds.WarrantyExtension && s.Status == SubscriptionStatuses.Paid));
    }

    [Fact]
    public async Task A_renewal_continues_the_same_panel_from_the_previous_end_just_before_it_expires_and_keeps_the_link()
    {
        var (ctx, h, package, eligible) = await ReadyAsync();
        await using var _ = ctx;
        var first = await PaidTermAsync(ctx, h, package, eligible[0]);
        // B: one minute before the extension ends — the manufacturer warranty ended long ago, so a NEW order for this panel is refused; the renewal is not.
        ctx.Clock.Now = first.EndsAt!.Value.AddMinutes(-1);
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Packages().PurchaseAsync(h.CustomerId,
            Buy(h, package, targets: [new AssetUnitsInput(eligible[0].Id, 1)]), None)).ErrorCode);
        var eligibility = (await ctx.Installation.PanelCoverage().EligibilityAsync(h.CustomerId, h.ContractId, None)).Value!;
        Assert.Contains(first.Id, eligibility.Kinds.Single(k => k.Kind == ServicePackageKinds.WarrantyExtension).RenewableSubscriptionIds);

        var renewal = await ctx.Packages().PurchaseAsync(h.CustomerId, Buy(h, package, renews: first.Id), None);   // the panel comes from the renewed term
        Assert.True(renewal.Succeeded, renewal.ErrorCode + " " + renewal.Message);
        Assert.Equal(UnitPrice, renewal.Value!.Checkout.Amount);
        await ctx.PayAsync(renewal.Value.Checkout);

        var renewed = await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == renewal.Value.SubscriptionIds[0]);
        Assert.Equal((SubscriptionStatuses.Paid, (Guid?)first.Id, first.EndsAt), (renewed.Status, renewed.RenewsSubscriptionId, renewed.StartsAt));   // continuous, no overlap
        Assert.Equal(AfterSalesRules.AddMonths(first.EndsAt!.Value, 12, ctx.Installation.Scheduling.Calendar.TimeZone), renewed.EndsAt);
        var allocation = await ctx.Db.ServiceCoverageAllocations.AsNoTracking().SingleAsync(a => a.SubscriptionId == renewed.Id);
        Assert.Equal((eligible[0].Id, 1, eligible[0].SerialNumber), (allocation.InstalledAssetId, allocation.UnitCount, allocation.CoveredSerialNumber));
        Assert.Equal(PaymentStatuses.Paid, (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == renewal.Value.Checkout.PaymentAttemptId)).Status);
    }

    [Fact]
    public async Task A_renewal_is_refused_for_another_panel_kind_or_term_twice_and_at_or_after_the_previous_end()
    {
        var (ctx, h, package, eligible) = await ReadyAsync();
        await using var _ = ctx;
        var packages = ctx.Packages();
        var first = await PaidTermAsync(ctx, h, package, eligible[0]);
        var shield = await SmartSolar.Tests.Unit.InstallationWorkflow.PerPanelServicePackageTests.PerPanelPackageAsync(ctx, h.AdminId, ServicePackageKinds.DisasterProtection, 700_000m);
        var disaster = await ctx.Packages().PurchaseAsync(h.CustomerId, new PurchaseInput(h.ContractId, shield.Id, false), None);
        await ctx.PayAsync(disaster.Value!.Checkout);
        ctx.Clock.Now = first.EndsAt!.Value.AddDays(-1);

        // A: another panel, 2 units, an unknown term (or one of another contract / customer), a term of another kind, with the contract payment.
        Assert.Equal(AfterSalesErrorCodes.PanelSelectionInvalid, (await packages.PurchaseAsync(h.CustomerId,
            Buy(h, package, targets: [new AssetUnitsInput(eligible[1].Id, 1)], renews: first.Id), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.PanelSelectionInvalid, (await packages.PurchaseAsync(h.CustomerId,
            Buy(h, package, targets: [new AssetUnitsInput(eligible[0].Id, 2)], renews: first.Id), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.SubscriptionNotFound, (await packages.PurchaseAsync(h.CustomerId, Buy(h, package, renews: Guid.NewGuid()), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await packages.PurchaseAsync(h.CustomerId, Buy(h, package, renews: disaster.Value.SubscriptionIds[0]), None)).ErrorCode);
        // (A paid 30/70 contract can never be paid again with a package: refused by the contract-state rule before the warranty-extension rule.)
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await packages.PurchaseAsync(h.CustomerId, Buy(h, package, includeContract: true, renews: first.Id), None)).ErrorCode);
        Assert.Equal(1, await ExtensionTermsAsync(ctx));

        // A: a second renewal of the same term while the first is open, and after it was paid.
        var once = await packages.PurchaseAsync(h.CustomerId, Buy(h, package, renews: first.Id), None);
        Assert.True(once.Succeeded, once.ErrorCode + " " + once.Message);
        var twice = await packages.PurchaseAsync(h.CustomerId, Buy(h, package, renews: first.Id), None);
        Assert.Equal(AfterSalesErrorCodes.TermOverlap, twice.ErrorCode);   // the open renewal reserves the panel for that period
        await ctx.PayAsync(once.Value!.Checkout);
        Assert.Equal(AfterSalesErrorCodes.TermOverlap, (await packages.PurchaseAsync(h.CustomerId, Buy(h, package, renews: first.Id), None)).ErrorCode);

        // B: exactly at the previous end, and after it, a term can no longer be renewed (no retroactive cover).
        foreach (var at in new[] { first.EndsAt.Value, first.EndsAt.Value.AddDays(1) })
        {
            ctx.Clock.Now = at;
            Assert.Equal(AfterSalesErrorCodes.InvalidState, (await packages.PurchaseAsync(h.CustomerId, Buy(h, package, renews: first.Id), None)).ErrorCode);
        }
        Assert.Equal(2, await ExtensionTermsAsync(ctx));   // the first term and its one renewal
    }
}
