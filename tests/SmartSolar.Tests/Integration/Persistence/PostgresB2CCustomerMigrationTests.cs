using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Integration.Persistence;

/// <summary>
/// <c>20261213142632_RemoveCorporateCustomerFields</c> (B2C cleanup, 2026-12-14) on a disposable local PostgreSQL database — never a shared one: the
/// customer's corporate columns are dropped, an individual customer's own data stays, Down re-adds the three columns empty (the values are documented as
/// not restorable) and Up applies again. Data is SYNTHETIC.
/// </summary>
public sealed class PostgresB2CCustomerMigrationTests
{
    private const string Migration = "20261213142632_RemoveCorporateCustomerFields";
    private const string Previous = "20261212194100_FinalSchemaCleanup";
    private static readonly string[] CorporateColumns = ["company_name", "customer_type", "tax_code"];

    private static async Task<List<string>> CustomerColumnsAsync(PostgresTestDatabase database)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT column_name FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'customer' ORDER BY column_name", connection);
        var columns = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) columns.Add(reader.GetString(0));
        return columns;
    }

    [PostgresFact]
    public async Task The_corporate_customer_columns_are_dropped_individual_data_stays_and_the_migration_rolls_back_and_applies_again()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var db = database.NewContext();
        Assert.Contains(Migration, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(PostgresTestDatabase.LatestMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());

        // At head: no corporate column; an individual customer (user + note) is stored and read through today's model.
        Assert.DoesNotContain(await CustomerColumnsAsync(database), c => CorporateColumns.Contains(c));
        var user = PreSurveyTestContext.NewUser("B2C migration customer");
        db.UserAccounts.Add(user);
        db.Customers.Add(PreSurveyTestContext.NewCustomer(user.Id));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        // Down: the three columns come back nullable and EMPTY (their values are not restorable); the individual's row is untouched.
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Previous);
        Assert.Equal(CorporateColumns, (await CustomerColumnsAsync(database)).Where(c => CorporateColumns.Contains(c)).OrderBy(c => c, StringComparer.Ordinal));
        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var read = new NpgsqlCommand(
                $"SELECT note, company_name IS NULL AND customer_type IS NULL AND tax_code IS NULL FROM customer WHERE user_id = '{user.Id}'", connection);
            await using var reader = await read.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(("Existing customer", true), (reader.GetString(0), reader.GetBoolean(1)));
        }

        // Up again (with the later FinalBusinessAndSchemaConsolidation): dropped, the row and its note kept, nothing pending.
        await migrator.MigrateAsync();
        Assert.DoesNotContain(await CustomerColumnsAsync(database), c => CorporateColumns.Contains(c));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        await using var check = database.NewContext();
        Assert.Equal("Existing customer", (await check.Customers.AsNoTracking().SingleAsync(c => c.UserId == user.Id)).Note);
    }
}
