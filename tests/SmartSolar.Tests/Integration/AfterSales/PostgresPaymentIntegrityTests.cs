using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.PostgresRace;

namespace SmartSolar.Tests.Integration.AfterSales;

/// <summary>
/// Real PostgreSQL backstops for payments on a disposable local database: a contract is paid once whichever checkout path the
/// customer used, a CONTRACT line always names its checkout's contract (once), and stored checkout / request references exist.
/// </summary>
public sealed class PostgresPaymentIntegrityTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(PostgresTestDatabase Database, AfterSalesTestContext Ctx)> WorldAsync()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        return (database, AfterSalesTestContext.CreateOn(database.NewContext()));
    }

    private static async Task<PostgresException> SqlFailsAsync(PostgresTestDatabase database, FormattableString sql)
    {
        await using var db = database.NewContext();
        return await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(sql));
    }

    [PostgresFact]
    public async Task A_contract_is_paid_once_when_two_contract_payment_links_are_both_paid()
    {
        // Arrange: a contract payment link, cancelled but still open in a browser tab, and then a new one. (The combined contract + package checkout
        // this test used before is unreachable since FinalSchemaCleanup, 2026-12-12: no package can be bundled with the contract any more.)
        var (database, ctx) = await WorldAsync();
        await using var _ = database;
        await using var __ = ctx;
        var (ready, contract) = await ContractTests.SignedAsync(ctx.Installation);
        var customer = ready.Survey.Request.Customer.Id;
        var first = (await ctx.Payments().CreateOrGetAttemptAsync(customer, contract.ContractId, None)).Value!;
        Assert.Equal(first.PaymentAttemptId, (await ctx.Payments().CreateOrGetAttemptAsync(customer, contract.ContractId, None)).Value!.PaymentAttemptId);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await ctx.Packages().PurchaseAsync(customer,
            new PurchaseInput(contract.ContractId, null, true), None)).ErrorCode);   // nothing to bundle
        Assert.True((await ctx.Payments().CancelCurrentAsync(customer, contract.ContractId, None)).Succeeded);
        var second = (await ctx.Payments().CreateOrGetAttemptAsync(customer, contract.ContractId, None)).Value!;
        Assert.NotEqual(first.PaymentAttemptId, second.PaymentAttemptId);

        // Act: the customer completes both; the two PayOS webhooks race.
        var webhooks = new[]
        {
            ctx.Installation.PayOs.Webhook(first.OrderCode, (long)first.Amount, "FT-FIRST"),
            ctx.Installation.PayOs.Webhook(second.OrderCode, (long)second.Amount, "FT-SECOND"),
        };
        await RaceAsync(database, 2, (db, i) => ctx.Payments(db).HandleWebhookAsync(webhooks[i], None));

        // Assert: one PAID checkout, one transition to PAID, the other money held for review (no refund).
        await using var check = database.NewContext();
        var attempts = await check.PaymentAttempts.AsNoTracking().Where(a => a.ContractId == contract.ContractId).ToListAsync();
        Assert.Single(attempts, a => a.Status == PaymentStatuses.Paid);
        Assert.Single(attempts, a => a.Status == PaymentStatuses.ReviewRequired);
        Assert.Equal(ContractStatuses.Paid, (await check.CustomerContracts.SingleAsync(c => c.Id == contract.ContractId)).Status);
        Assert.Equal(1, await check.ContractEvents.CountAsync(e => e.ContractId == contract.ContractId && e.ToStatus == ContractStatuses.Paid));
    }

    [PostgresFact]
    public async Task A_checkout_whose_order_code_repeats_an_issued_one_gets_a_fresh_code()
    {
        // Under the frozen test clock two checkouts can draw the same order code (same second, same 4 random digits, 1 in 10 000); the order-code
        // index must make the second checkout draw again instead of failing with PAYMENT_CHECKOUT_IN_PROGRESS. (It used a combined contract + package
        // checkout before FinalSchemaCleanup, 2026-12-12; the contract-only checkout runs the same order-code path.)
        var (database, ctx) = await WorldAsync();
        await using var _ = database;
        await using var __ = ctx;
        var (ready, contract) = await ContractTests.SignedAsync(ctx.Installation);
        var customer = ready.Survey.Request.Customer.Id;
        var codes = new Queue<long>([7_924_652_005_645, 7_924_652_005_645, 7_924_652_005_646]);
        ctx.Installation.OrderCodes = _ => codes.Dequeue();
        Assert.True((await ctx.Payments().CreateOrGetAttemptAsync(customer, contract.ContractId, None)).Succeeded);
        Assert.True((await ctx.Payments().CancelCurrentAsync(customer, contract.ContractId, None)).Succeeded);

        var again = await ctx.Payments().CreateOrGetAttemptAsync(customer, contract.ContractId, None);

        Assert.True(again.Succeeded, again.ErrorCode);
        Assert.Equal(7_924_652_005_646, again.Value!.OrderCode);
        Assert.Empty(codes);
        await using var check = database.NewContext();
        Assert.Equal(2, await check.PaymentAttempts.CountAsync(a => a.ContractId == contract.ContractId));
    }

    [PostgresFact]
    public async Task The_database_rejects_contract_lines_that_repeat_or_name_another_checkout()
    {
        // Arrange: the contract was paid by a contract-only checkout; a package was then bought in a service-only checkout.
        var (database, ctx) = await WorldAsync();
        await using var _ = database;
        await using var __ = ctx;
        var h = await ctx.HandedOverAsync();
        var shield = await SmartSolar.Tests.Unit.InstallationWorkflow.PerPanelServicePackageTests.PerPanelPackageAsync(ctx, h.AdminId, ServicePackageKinds.DisasterProtection, 700_000m);
        var bought = await ctx.Packages().PurchaseAsync(h.CustomerId, new PurchaseInput(h.ContractId, shield.Id, false), None);
        Assert.True(bought.Succeeded, bought.Message);
        var contractCheckout = await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.ContractId == h.ContractId);
        var serviceCheckout = bought.Value!.Checkout.PaymentAttemptId;

        // Act / Assert: a CONTRACT line inside a checkout that is not for that contract (here: service-only).
        var foreign = await SqlFailsAsync(database, $"""
            INSERT INTO payment_attempt_item (id, payment_attempt_id, item_type, contract_id, amount, status)
            VALUES ({Guid.NewGuid()}, {serviceCheckout}, 'CONTRACT', {h.ContractId}, 1000, 'SETTLED')
            """);
        Assert.Equal(("fk_payment_attempt_item_attempt_contract", PostgresErrorCodes.ForeignKeyViolation), (foreign.ConstraintName, foreign.SqlState));

        // The matching checkout accepts one CONTRACT line, never two.
        await using (var db = database.NewContext())
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO payment_attempt_item (id, payment_attempt_id, item_type, contract_id, amount, status)
                VALUES ({Guid.NewGuid()}, {contractCheckout.Id}, 'CONTRACT', {h.ContractId}, {contractCheckout.Amount}, 'SETTLED')
                """);
        var twice = await SqlFailsAsync(database, $"""
            INSERT INTO payment_attempt_item (id, payment_attempt_id, item_type, contract_id, amount, status)
            VALUES ({Guid.NewGuid()}, {contractCheckout.Id}, 'CONTRACT', {h.ContractId}, {contractCheckout.Amount}, 'PENDING')
            """);
        Assert.Equal(("ux_payment_attempt_item_attempt_contract", PostgresErrorCodes.UniqueViolation), (twice.ConstraintName, twice.SqlState));
    }

    [PostgresFact]
    public async Task Stored_checkout_and_request_references_must_point_to_existing_rows()
    {
        // Arrange: an active package term (a historical installation-wide term, seeded as the data it left).
        var (database, ctx) = await WorldAsync();
        await using var _ = database;
        await using var __ = ctx;
        var h = await ctx.HandedOverAsync();
        var term = await ctx.ActiveTermAsync(h, await ctx.PackageAsync(h.AdminId, ServicePackageKinds.Maintenance));
        var missing = Guid.NewGuid();

        // Act / Assert
        var attempt = await SqlFailsAsync(database, $"UPDATE service_subscription SET current_payment_attempt_id = {missing} WHERE id = {term.Id}");
        Assert.Equal("fk_service_subscription_current_payment_attempt", attempt.ConstraintName);
    }
}
