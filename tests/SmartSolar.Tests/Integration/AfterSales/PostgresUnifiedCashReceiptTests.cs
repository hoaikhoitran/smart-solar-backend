using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;
using SmartSolar.Tests.Unit.InstallationWorkflow;

namespace SmartSolar.Tests.Integration.AfterSales;

/// <summary>
/// Unified cash receipts (2026-11-27) on a disposable PostgreSQL database: migration compatibility of the receipt table, which Business V4 keeps as read-only
/// history (receipts are no longer written by the API; the legacy rows are seeded directly).
/// </summary>
[Collection(WallClockSensitiveCollection.Name)]
public sealed class PostgresUnifiedCashReceiptTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Previous = "20261127021802_TechnicianCashReceipts";
    private const string UnifiedCashReceiptsMigration = "20261127124918_UnifiedCashReceipts";

    [PostgresFact]
    public async Task UC28_existing_installment_receipts_survive_up_down_up_and_down_is_refused_once_after_sales_receipts_exist()
    {
        // Seeded at the latest schema with today's code, then rewound to the last reversible schema (see RewindToSchemaAsync).
        await using var database = await PostgresTestDatabase.CreateAsync();
        // An installment receipt (the only kind before this migration), then back to the previous schema with the row in place.
        await using (var installation = InstallationWorkflowTestContext.CreateOn(database.NewContext()))
        {
            var flow = await PaymentPlanFlow.AgreedAsync(installation);
            // A deposit-first 30/70 contract as stored before the review lifecycle (cash chosen for the deposit while the contract is a DRAFT).
            await PaymentPlanFlow.LegacyDepositFirstAsync(installation, flow);
            var attemptId = await TechnicianCashConfirmationTests.CashChosenAsync(installation, flow, 1);
            await TechnicianCashConfirmationTests.LegacyReceiptAsync(installation, flow, 1, attemptId, "PT-LEGACY-1");
        }
        await database.RewindToSchemaAsync(PostgresTestDatabase.LastReversibleMigration);
        await using (var down = database.NewContext()) await down.GetService<IMigrator>().MigrateAsync(Previous);
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        async Task<object?> ScalarAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM information_schema.columns WHERE table_name = 'cash_receipt_submission' AND column_name = 'kind'"));
        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM cash_receipt_submission WHERE receipt_number = 'PT-LEGACY-1' AND contract_id IS NOT NULL AND contract_installment_id IS NOT NULL"));

        // Up again: the stored row becomes an INSTALLMENT receipt, unchanged otherwise, and satisfies the new context constraint.
        await using (var up = database.NewContext()) await up.GetService<IMigrator>().MigrateAsync(PostgresTestDatabase.LastReversibleMigration);   // not to head: a later Down must not cross LegacySchemaCleanup
        Assert.Equal("INSTALLMENT", await ScalarAsync("SELECT kind FROM cash_receipt_submission WHERE receipt_number = 'PT-LEGACY-1'"));
        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM pg_constraint WHERE conname = 'ck_cash_receipt_submission_context'"));
        // A row with a mixed context is refused by the database.
        await using (var mixed = new NpgsqlCommand("UPDATE cash_receipt_submission SET kind = 'SERVICE_QUOTATION' WHERE receipt_number = 'PT-LEGACY-1'", connection))
            Assert.Equal(PostgresErrorCodes.CheckViolation, (await Assert.ThrowsAsync<PostgresException>(() => mixed.ExecuteNonQueryAsync())).SqlState);
        await connection.CloseAsync();

        // Today's model reads the row (on the latest schema), then today's code writes an after-sales receipt, and the data is rewound again.
        await using (var head = database.NewContext()) await head.Database.MigrateAsync();
        await using (var read = database.NewContext())
        {
            var row = await read.CashReceiptSubmissions.AsNoTracking().SingleAsync(r => r.ReceiptNumber == "PT-LEGACY-1");
            Assert.Equal((CashReceiptKinds.Installment, (Guid?)null, (Guid?)null), (row.Kind, row.ServiceQuotationId, row.ServiceRequestId));
            Assert.NotNull(row.ContractInstallmentId);
        }

        // Once an after-sales receipt exists, Down is refused and nothing changes.
        await using (var afterSales = AfterSalesTestContext.CreateOn(database.NewContext()))
        {
            var t = await AfterSalesTechnicianCashTests.TechnicianQuotedAsync(afterSales);
            var attemptId = await AfterSalesTechnicianCashTests.CashOpenedAsync(afterSales, t.H.TechnicianId, t.Quotation.QuotationId);
            await AfterSalesTechnicianCashTests.LegacyReceiptAsync(afterSales, t, attemptId, "PT-AS-NEW");
        }
        await database.RewindToSchemaAsync(PostgresTestDatabase.LastReversibleMigration);
        // Later additive migrations (2026-12-01 material usage / request keys) are stepped down first, so the attempt starts at UnifiedCashReceipts.
        await using (var later = database.NewContext())
            await later.GetService<IMigrator>().MigrateAsync(UnifiedCashReceiptsMigration);
        await using (var refused = database.NewContext())
            Assert.Contains("Down refused", (await Assert.ThrowsAnyAsync<Exception>(() => refused.GetService<IMigrator>().MigrateAsync(Previous))).Message);
        await using (var after = database.NewContext())
        {
            Assert.Equal(UnifiedCashReceiptsMigration, (await after.Database.GetAppliedMigrationsAsync()).Last());
            Assert.Equal(2, await after.CashReceiptSubmissions.CountAsync());
            await after.Database.MigrateAsync();
            Assert.Empty(await after.Database.GetPendingMigrationsAsync());
        }
    }
}
