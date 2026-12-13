using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;

namespace SmartSolar.Tests.Integration.InstallationWorkflow;

/// <summary>
/// Migration 20261212…_SimplifiedInstallationStartAndNoRefund on PostgreSQL over representative earlier data: historical unapplied money written as
/// refund_record "refund requests" is carried over to unapplied_payment once (idempotent, traceable), every other refund row (a Business V3 failed-repair
/// refund still APPROVED) stays untouched in refund_record and is never executed, paid money and installments are unchanged, the retired readiness default
/// is dropped, and Down is refused once new-model data exists. Then FinalSchemaCleanup (2026-12-12) refuses to drop refund_record while the APPROVED
/// refund is not carried over, and with the owner's acknowledgement archives every refund row into after_sales_event without touching any money.
/// </summary>
public sealed class PostgresSimplifiedInstallationMigrationTests
{
    private const string V4Migration = "20261211155912_ContractSignBeforeDepositAndDirectCash";
    private const string BeforeFinalCleanup = "20261212192454_OverdueNotificationTracking";

    [PostgresFact]
    public async Task Historical_refund_rows_and_paid_money_survive_the_upgrade_unapplied_money_is_carried_over_once_and_nothing_is_refunded()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        Guid paidAttempt, customer;
        await using (var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext()))
        {
            var flow = await TestSupport.PaymentPlanFlow.AgreedAsync(ctx);
            await TestSupport.PaymentPlanFlow.PayCashAsync(ctx, flow, 1);
            paidAttempt = (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Status == SmartSolar.Modules.Payments.PaymentStatuses.Paid)).Id;
            customer = flow.CustomerId;
        }
        // The database as an earlier version left it (V4 schema), with its refund_record history.
        await database.RewindToSchemaAsync(V4Migration);
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        async Task<string> RowAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
                rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "-" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
            return string.Join(";", rows);
        }
        async Task ExecAsync(string sql) { await using var command = new NpgsqlCommand(sql, connection); await command.ExecuteNonQueryAsync(); }

        var unappliedId = Guid.NewGuid();
        var approvedRefundId = Guid.NewGuid();
        await ExecAsync($"""
            INSERT INTO refund_record (id, customer_user_id, payment_attempt_id, original_amount, reason, status, created_at, updated_at, revision)
            VALUES ('{unappliedId}', '{customer}', '{paidAttempt}', 1500000, 'Payment 4711 received but not applied: The contract was already paid by another attempt.',
                    'PENDING_APPROVAL', now() - interval '3 days', now() - interval '3 days', 0),
                   ('{approvedRefundId}', '{customer}', '{paidAttempt}', 800000, 'Failed paid repair: refund parts 500000 + labor 300000', 'APPROVED',
                    now() - interval '2 days', now() - interval '2 days', 0);
            UPDATE refund_record SET approved_amount = 800000, approved_by_user_id = customer_user_id, approved_at = created_at WHERE id = '{approvedRefundId}';
            """);
        const string Refunds = "SELECT id, status, original_amount, coalesce(approved_amount, 0), reason, created_at FROM refund_record ORDER BY id";
        const string Money = "SELECT id, status, amount, coalesce(amount_paid, 0), paid_at, provider_reference FROM payment_attempt ORDER BY id";
        const string Installments = "SELECT id, status, coalesce(paid_amount, 0), paid_at FROM contract_installment ORDER BY id";
        var before = new[] { Refunds, Money, Installments }.Select(q => RowAsync(q).Result).ToArray();
        Assert.Contains("PENDING", await RowAsync("SELECT column_default FROM information_schema.columns WHERE table_name = 'installation_project' AND column_name = 'readiness_status'"));

        // Up to the last migration before FinalSchemaCleanup (which drops refund_record).
        await using (var up = database.NewContext()) await up.GetService<IMigrator>().MigrateAsync(BeforeFinalCleanup);
        Assert.Equal(before, new[] { Refunds, Money, Installments }.Select(q => RowAsync(q).Result).ToArray());   // history and money unchanged
        Assert.Equal($"{paidAttempt}|{customer}|1500000.00|{unappliedId}",
            await RowAsync("SELECT payment_attempt_id, customer_user_id, amount, legacy_refund_record_id FROM unapplied_payment"));   // only the unapplied row, once
        Assert.Equal("-", await RowAsync("SELECT coalesce(column_default, '-') FROM information_schema.columns WHERE table_name = 'installation_project' AND column_name = 'readiness_status'"));

        // Down while only carried-over rows exist is lossless (they are still in refund_record); Up again carries them over once more, exactly once.
        await using (var down = database.NewContext()) await down.GetService<IMigrator>().MigrateAsync(V4Migration);
        await using (var up = database.NewContext()) await up.GetService<IMigrator>().MigrateAsync(BeforeFinalCleanup);
        Assert.Equal("1", await RowAsync("SELECT count(*) FROM unapplied_payment"));
        Assert.Equal(before, new[] { Refunds, Money, Installments }.Select(q => RowAsync(q).Result).ToArray());

        // New-model data (a money record not carried over): Down is refused and nothing changes.
        await ExecAsync($"""
            INSERT INTO unapplied_payment (id, payment_attempt_id, customer_user_id, amount, reason, recorded_at)
            VALUES ('{Guid.NewGuid()}', '{paidAttempt}', '{customer}', 1000, 'Payment received but not applied: test', now());
            """);
        await using (var refused = database.NewContext())
            Assert.Contains("Down refused", (await Record.ExceptionAsync(() => refused.GetService<IMigrator>().MigrateAsync(V4Migration)))?.ToString());
        // The later (reversible) migrations were rolled back first, each in its own transaction; the guarded migration stays applied.
        await using (var check = database.NewContext())
            Assert.Equal("20261212060559_SimplifiedInstallationStartAndNoRefund", (await check.Database.GetAppliedMigrationsAsync()).Last());

        // FinalSchemaCleanup: the APPROVED refund (not carried over) blocks the drop; nothing changes.
        await using (var blocked = database.NewContext())
            Assert.Contains("open refund records not in unapplied_payment 1", (await Record.ExceptionAsync(() => blocked.Database.MigrateAsync()))?.ToString());
        Assert.Equal(before[0], await RowAsync(Refunds));
        // With the owner's written acceptance (session setting): every refund row is archived, then the table is dropped; money is untouched.
        var acknowledged = new NpgsqlConnectionStringBuilder(database.ConnectionString) { Options = "-c smartsolar.final_cleanup_ack=ACCEPT_LISTED_LOSSES" };
        await using (var ack = new SmartSolar.Infrastructure.Persistence.AppDbContext(new DbContextOptionsBuilder<SmartSolar.Infrastructure.Persistence.AppDbContext>()
            .UseNpgsql(acknowledged.ConnectionString).Options))
            await ack.Database.MigrateAsync();
        Assert.Equal("-", await RowAsync("SELECT coalesce(to_regclass('public.refund_record')::text, '-')"));
        Assert.Equal($"{approvedRefundId}|APPROVED;{unappliedId}|PENDING_APPROVAL", await RowAsync("""
            SELECT subject_id, detail::jsonb ->> 'status' FROM after_sales_event WHERE event_type = 'REFUND_RECORD_ARCHIVED' ORDER BY 2
            """));
        Assert.Equal("2", await RowAsync("SELECT count(*) FROM unapplied_payment"));
        Assert.Equal(before[1..], new[] { Money, Installments }.Select(q => RowAsync(q).Result).ToArray());
        await using (var check = database.NewContext())
            Assert.Equal(PostgresTestDatabase.LatestMigration, (await check.Database.GetAppliedMigrationsAsync()).Last());
    }
}
