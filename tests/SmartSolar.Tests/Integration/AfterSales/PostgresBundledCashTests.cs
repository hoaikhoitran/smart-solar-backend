using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.PostgresRace;

namespace SmartSolar.Tests.Integration.AfterSales;

/// <summary>
/// E2E-09 on a disposable PostgreSQL database. The combined contract + package checkout (2026-11-18) is unreachable since the final cleanup
/// (2026-12-12): periodic maintenance is no longer sold and disaster protection is sold per panel after handover, so concurrent "buy with the
/// contract" clicks must all be refused without leaving a checkout, an order or a payment line behind.
/// </summary>
public sealed class PostgresBundledCashTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [PostgresFact]
    public async Task E2E_09_Concurrent_bundle_purchases_are_all_refused_and_leave_nothing_behind()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var admin = await ctx.Installation.Scheduling.Inner.SeedUserAsync("Admin");
        var shield = await ctx.PackageAsync(admin.Id, ServicePackageKinds.DisasterProtection, price: 1_500_000m);
        var (ready, contract) = await ContractTests.SignedAsync(ctx.Installation);
        var customer = ready.Survey.Request.Customer.Id;

        // An installation-wide disaster package cannot be bundled (2026-12-10: disaster protection is sold per panel, after handover).
        Assert.Equal(AfterSalesErrorCodes.PricingUnitMismatch, (await ctx.Packages().PurchaseAsync(customer,
            new PurchaseInput(contract.ContractId, shield.Id, true, PaymentMethods.Cash), None)).ErrorCode);
        // Five concurrent "buy with cash" clicks without a sellable package: every one is refused.
        var purchases = await RaceAsync(database, 5, (db, _) => AfterSalesTestContext.CreateOn(db).Packages(db)
            .PurchaseAsync(customer, new PurchaseInput(contract.ContractId, null, true, PaymentMethods.Cash), None));
        Assert.All(purchases, p => Assert.Equal(AfterSalesErrorCodes.ValidationFailed, p.ErrorCode));

        await using var check = database.NewContext();
        Assert.Equal(0, await check.PaymentAttempts.CountAsync(a => a.ContractId == contract.ContractId));
        Assert.Equal(0, await check.PaymentAttemptItems.CountAsync());
        Assert.Equal(0, await check.ServiceSubscriptions.CountAsync(s => s.ContractId == contract.ContractId));
        Assert.Equal(ContractStatuses.Signed, (await check.CustomerContracts.SingleAsync(c => c.Id == contract.ContractId)).Status);
    }
}
