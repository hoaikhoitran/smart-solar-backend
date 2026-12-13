using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>PKG-IMG-008: changing or removing a package's cover never touches what customers already bought (the purchase snapshot).</summary>
public sealed class PackageImageHistoryTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task PKG_IMG_008_Changing_and_removing_the_cover_leaves_purchased_orders_unchanged()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var admin = h.AdminId;
        PackageInput Shield(string? image) => new(ServicePackageKinds.DisasterProtection, "Panel storm shield", "Storm support", 700_000m, 12, ["STORM"], 70m, 5_000_000m,
            8_000_000m, true, image, "PER_PANEL");
        var created = await ctx.Packages().CreatePackageAsync(admin, Shield("https://cdn.example.com/first.jpg"), None);
        Assert.True(created.Succeeded, created.Message);
        var bought = await ctx.Packages().PurchaseAsync(h.CustomerId, new PurchaseInput(h.ContractId, created.Value!.PackageId, false), None);
        Assert.True(bought.Succeeded, bought.Message);
        var before = await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync();

        var replaced = await ctx.Packages().UpdatePackageAsync(admin, created.Value.PackageId, Shield("https://cdn.example.com/second.jpg"), created.Value.Revision, None);
        Assert.True(replaced.Succeeded, replaced.Message);
        var removed = await ctx.Packages().UpdatePackageAsync(admin, created.Value.PackageId, Shield(null), replaced.Value!.Revision, None);
        Assert.True(removed.Succeeded, removed.Message);
        Assert.Null(removed.Value!.ImageUrl);

        var after = await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync();
        Assert.Equal((before.PackageName, before.Price, before.DurationMonths, before.VisitMonths, before.Status, before.Revision, before.UpdatedAt),
            (after.PackageName, after.Price, after.DurationMonths, after.VisitMonths, after.Status, after.Revision, after.UpdatedAt));
        Assert.Equal(before.CurrentPaymentAttemptId, after.CurrentPaymentAttemptId);
        var lines = await ctx.Db.PaymentAttemptItems.AsNoTracking().Where(i => i.SubscriptionId == after.Id).ToListAsync();
        Assert.Equal(bought.Value!.Checkout.Amount, Assert.Single(lines).Amount);
    }
}
