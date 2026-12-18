using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Integration.InstallationWorkflow;

/// <summary>
/// MIGRATION 20261214045751_ContractAndQuotationTermsUnboundedText on a disposable PostgreSQL database: <c>quotation.terms</c> and
/// <c>customer_contract.terms</c> are unbounded text, texts far longer than the former 4,000 / 8,000-character limits are stored and read back complete,
/// Down refuses (never truncates) while such a text exists, and Down / Up round-trips the column types without changing any stored text.
/// </summary>
public sealed class PostgresTermsMigrationTests
{
    private const string Migration = "20261214045751_ContractAndQuotationTermsUnboundedText";
    private const string Previous = "20261213184650_FinalBusinessAndSchemaConsolidation";

    private static Task<string> ColumnTypeAsync(DbContext db, string table)
        => db.Database.SqlQueryRaw<string>(
            $"SELECT data_type AS \"Value\" FROM information_schema.columns WHERE table_name = '{table}' AND column_name = 'terms'").SingleAsync();

    private static string Clauses(int count, string subject)
        => string.Join("\n", Enumerable.Range(1, count).Select(i => $"{i}. {subject} số {i} giữa Bên A và Bên B về phạm vi công việc và nghĩa vụ của các bên."));

    [PostgresFact]
    public async Task Quotation_and_contract_terms_are_unbounded_text_long_texts_are_kept_complete_and_Down_refuses_instead_of_truncating()
    {
        var (database, ctx) = await PostgresRace.WorldAsync();
        await using (database)
        await using (ctx)
        {
            var flow = await PaymentPlanFlow.AgreedAsync(ctx);
            var quotationId = flow.Cart.Quotation.QuotationId;
            await using var db = database.NewContext();
            Assert.Contains(Migration, await db.Database.GetAppliedMigrationsAsync());
            Assert.Equal(("text", "text"), (await ColumnTypeAsync(db, "quotation"), await ColumnTypeAsync(db, "customer_contract")));

            // 12,000+ characters of quotation terms and 20,000+ characters of contract text: stored and read back exactly.
            var quotationShort = (await db.Quotations.AsNoTracking().SingleAsync(q => q.Id == quotationId)).Terms;
            var contractShort = (await db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Terms!;
            var quotationLong = Clauses(130, "Thỏa thuận trong báo giá");
            var contractLong = contractShort + "\n" + Clauses(250, "Thỏa thuận bổ sung");
            Assert.True(quotationLong.Length > 12_000 && contractLong.Length > 20_000);
            await db.Quotations.Where(q => q.Id == quotationId).ExecuteUpdateAsync(s => s.SetProperty(q => q.Terms, quotationLong));
            await db.CustomerContracts.Where(c => c.Id == flow.ContractId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Terms, contractLong));
            await using (var read = database.NewContext())
            {
                Assert.Equal(quotationLong, (await read.Quotations.AsNoTracking().SingleAsync(q => q.Id == quotationId)).Terms);
                Assert.Equal(contractLong, (await read.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Terms);
            }

            // Down would shorten the columns: refused while a longer text exists (quotation, then contract); nothing changes.
            var refused = await Record.ExceptionAsync(() => db.GetService<IMigrator>().MigrateAsync(Previous));
            Assert.Contains("quotation.terms holds texts longer than 4000 characters", refused?.ToString());
            await db.Quotations.Where(q => q.Id == quotationId).ExecuteUpdateAsync(s => s.SetProperty(q => q.Terms, quotationShort));
            refused = await Record.ExceptionAsync(() => db.GetService<IMigrator>().MigrateAsync(Previous));
            Assert.Contains("customer_contract.terms holds texts longer than 8000 characters", refused?.ToString());
            await using (var after = database.NewContext())
            {
                // Later migrations were stepped down first (each in its own transaction); the refusal stops at this one.
                Assert.Equal(Migration, (await after.Database.GetAppliedMigrationsAsync()).Last());
                Assert.Equal(contractLong, (await after.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Terms);
            }

            // With every text within the former limits, Down / Up round-trips the types and keeps the stored texts.
            await db.CustomerContracts.Where(c => c.Id == flow.ContractId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Terms, contractShort));
            await using (var down = database.NewContext())
            {
                await down.GetService<IMigrator>().MigrateAsync(Previous);
                Assert.Equal(("character varying", "character varying"),
                    (await ColumnTypeAsync(down, "quotation"), await ColumnTypeAsync(down, "customer_contract")));
                Assert.Equal(contractShort, await down.Database.SqlQueryRaw<string>(
                    $"SELECT terms AS \"Value\" FROM customer_contract WHERE id = '{flow.ContractId}'").SingleAsync());
            }
            await using (var up = database.NewContext())
            {
                await up.Database.MigrateAsync();
                Assert.Equal(("text", "text"), (await ColumnTypeAsync(up, "quotation"), await ColumnTypeAsync(up, "customer_contract")));
                Assert.Empty(await up.Database.GetPendingMigrationsAsync());
                Assert.Equal(quotationShort, (await up.Quotations.AsNoTracking().SingleAsync(q => q.Id == quotationId)).Terms);
                Assert.Equal(contractShort, (await up.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Terms);
            }
        }
    }
}
