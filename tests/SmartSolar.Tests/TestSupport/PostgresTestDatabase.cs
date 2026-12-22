using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SmartSolar.Infrastructure.Persistence;

namespace SmartSolar.Tests.TestSupport;

/// <summary>
/// Runs only when SMARTSOLAR_TEST_POSTGRES points at a disposable LOCAL PostgreSQL server
/// (host must be localhost or 127.0.0.1); otherwise the test is reported as skipped.
/// </summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string Variable = "SMARTSOLAR_TEST_POSTGRES";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = $"Set {Variable} to a disposable local PostgreSQL connection string to run.";
        }
    }
}

/// <summary>Creates a uniquely named database, applies every EF migration, and drops it on dispose.</summary>
public sealed class PostgresTestDatabase : IAsyncDisposable
{
    private readonly string _adminConnection;

    private PostgresTestDatabase(string adminConnection, string connectionString, string name)
    {
        _adminConnection = adminConnection;
        ConnectionString = connectionString;
        Name = name;
    }

    public string ConnectionString { get; }
    public string Name { get; }

    /// <summary>
    /// The last migration whose Down is supported. <c>20261203185505_LegacySchemaCleanup</c> after it is irreversible (its Down throws): a test that
    /// steps down to an older migration starts from a database migrated FORWARD to this version, never through that Down.
    /// </summary>
    public const string LastReversibleMigration = "20261203164330_DatabaseIntegrityHardening";

    /// <summary>Migrations after 20261208152909_AssetSerialAndOffSiteRepair, in order (appended to the hard-coded pending lists of the migration tests).</summary>
    public static readonly string[] MigrationsAfterAssetSerial =
    [
        "20261210070547_WarrantyExtensionMvp", "20261210081831_ChecklistEvidenceOptional", "20261210102909_CashReceiptServicePackage",
        "20261211072726_BusinessV3StructuredWarranty", "20261211155912_ContractSignBeforeDepositAndDirectCash",
        "20261212060559_SimplifiedInstallationStartAndNoRefund", "20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity",
        "20261212150027_ReplacementPurchaseAndPackageDisclosure", "20261212192454_OverdueNotificationTracking", "20261212194100_FinalSchemaCleanup",
        "20261213142632_RemoveCorporateCustomerFields", "20261213184650_FinalBusinessAndSchemaConsolidation",
        "20261214045751_ContractAndQuotationTermsUnboundedText", "20261218044225_SelectedSimulationAlgorithmVersionLength",
        "20261218075528_OnSiteReplacementPurchaseOrigin", LatestMigration,
    ];

    /// <summary>The newest migration (2026-12-21: replacement purchase survey reuse — nullable report appointment, reused-from report and version).</summary>
    public const string LatestMigration = "20261221153405_ReplacementSurveyReuse";

    /// <summary>The irreversible migration right after <see cref="LastReversibleMigration"/>.</summary>
    public const string IrreversibleMigration = "20261203185505_LegacySchemaCleanup";

    /// <param name="withPendingSchema">Asserts the Installation Flow + knowledge base tables exist (they are created by the migrations).</param>
    /// <param name="upToMigration">Stops after this migration (for migration Down tests); null applies every migration.</param>
    public static async Task<PostgresTestDatabase> CreateAsync(bool withPendingSchema = false, string? upToMigration = null)
    {
        var raw = Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable)
                  ?? throw new InvalidOperationException($"{PostgresFactAttribute.Variable} is not set.");
        var builder = new NpgsqlConnectionStringBuilder(raw);
        if (builder.Host is not ("127.0.0.1" or "localhost"))
            throw new InvalidOperationException("Refusing to run PostgreSQL tests against a non-local host.");

        var name = $"smartsolar_test_{Guid.NewGuid():N}";
        builder.Database = "postgres";
        var admin = builder.ConnectionString;
        await using (var connection = new NpgsqlConnection(admin))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        builder.Database = name;
        var database = new PostgresTestDatabase(admin, builder.ConnectionString, name);
        await using var db = database.NewContext();
        // Every EF migration, including InstallationWorkflowAndKnowledgeBase (the Installation Flow and
        // knowledge-base tables with their manual exclusion constraint), applied only to this throwaway database.
        if (upToMigration is null) await db.Database.MigrateAsync();
        else await db.GetService<IMigrator>().MigrateAsync(upToMigration);
        if (withPendingSchema)
        {
            // Kept for callers written before the migration existed: the schema now comes from the migration.
            var exists = await db.Database.SqlQueryRaw<bool>("SELECT to_regclass('public.file_reference') IS NOT NULL AS \"Value\"").SingleAsync();
            if (!exists) throw new InvalidOperationException("The InstallationWorkflowAndKnowledgeBase migration did not create the expected tables.");
        }
        return database;
    }

    public AppDbContext NewContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(ConnectionString, o => o.EnableRetryOnFailure(3, TimeSpan.FromSeconds(2), null))
        .Options);

    /// <summary>
    /// Historical-migration fixture (2026-12-12). A migration test needs representative rows written at an OLD schema, but the scenario builders run
    /// today's code, whose entities map columns and tables that later migrations added (e.g. <c>on_site_survey.electrical_suitability</c>, Business
    /// V3): seeding straight into the old schema fails. So the scenario is seeded on this database at the LATEST schema, then this method rebuilds
    /// the database at <paramref name="migration"/> (migrated forward from empty, never through an irreversible Down) and copies every row, keeping
    /// only the tables and columns that schema has — exactly the data a deployment of that version held. Foreign-key and guard triggers are
    /// bypassed during the copy (the rows were valid when written); CHECK, NOT NULL and UNIQUE constraints of the old schema still apply, so a
    /// row the old schema could not hold fails loudly instead of being silently altered. Sequences keep their positions. The rebuilt database
    /// takes this database's name, so contexts and connection strings created before the call keep working (pools are cleared).
    /// <paramref name="omitRowsTheOldSchemaRejects"/> (explicit opt-in per table): rows of these tables that fail a CHECK constraint of the old schema
    /// (e.g. a file purpose introduced later) are left out — that version could never have stored them; every other table still fails loudly.
    /// </summary>
    public async Task RewindToSchemaAsync(string migration, params string[] omitRowsTheOldSchemaRejects)
    {
        var target = await CreateAsync(upToMigration: migration);
        try
        {
            await using (var source = new NpgsqlConnection(ConnectionString))
            await using (var destination = new NpgsqlConnection(target.ConnectionString))
            {
                await source.OpenAsync();
                await destination.OpenAsync();
                var available = await ColumnsAsync(source);
                var wanted = await ColumnsAsync(destination);
                await using var tx = await destination.BeginTransactionAsync();
                await ExecuteAsync(destination, "SET LOCAL session_replication_role = replica");
                foreach (var (table, columns) in wanted)
                {
                    if (table == "__EFMigrationsHistory" || !available.TryGetValue(table, out var sourceColumns)) continue;
                    var shared = columns.Where(c => sourceColumns.ContainsKey(c.Key)).Select(c => c.Key).ToList();
                    if (shared.Count == 0) continue;
                    var required = columns.Where(c => !sourceColumns.ContainsKey(c.Key) && c.Value).Select(c => c.Key).ToList();
                    if (required.Count > 0 && await ScalarAsync<long>(source, $"SELECT count(*) FROM \"{table}\"") > 0)
                        throw new InvalidOperationException($"{table} has rows but {migration} requires columns the latest schema no longer has: {string.Join(", ", required)}.");
                    var list = string.Join(", ", shared.Select(c => $"\"{c}\""));
                    var filter = "";
                    if (omitRowsTheOldSchemaRejects.Contains(table))
                    {
                        var checks = new List<string>();
                        await using (var command = new NpgsqlCommand(
                            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'c' AND conrelid = ('public.\"' || @t || '\"')::regclass", destination))
                        {
                            command.Parameters.AddWithValue("t", table);
                            await using var r = await command.ExecuteReaderAsync();
                            while (await r.ReadAsync()) checks.Add(r.GetString(0).Replace(" NOT VALID", "")["CHECK ".Length..]);
                        }
                        if (checks.Count > 0) filter = " WHERE " + string.Join(" AND ", checks.Select(c => $"({c}) IS NOT FALSE"));
                    }
                    using (var reader = await source.BeginTextExportAsync($"COPY (SELECT {list} FROM \"{table}\"{filter}) TO STDOUT"))
                    await using (var writer = await destination.BeginTextImportAsync($"COPY \"{table}\" ({list}) FROM STDIN"))
                    {
                        var buffer = new char[81920];
                        int read;
                        while ((read = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0) await writer.WriteAsync(buffer, 0, read);
                    }
                }
                // Sequences (order codes, serial numbers) continue where the seeded database left them.
                await using (var command = new NpgsqlCommand("SELECT sequencename FROM pg_sequences WHERE schemaname = 'public'", destination, tx))
                {
                    var names = new List<string>();
                    await using (var r = await command.ExecuteReaderAsync()) while (await r.ReadAsync()) names.Add(r.GetString(0));
                    foreach (var name in names)
                    {
                        await using var position = new NpgsqlCommand($"SELECT last_value, is_called FROM \"{name}\"", source);
                        long last; bool called;
                        try
                        {
                            await using var r = await position.ExecuteReaderAsync();
                            if (!await r.ReadAsync()) continue;
                            (last, called) = (r.GetInt64(0), r.GetBoolean(1));
                        }
                        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UndefinedTable) { continue; }
                        await using var set = new NpgsqlCommand($"SELECT setval('\"{name}\"', {last}, {(called ? "true" : "false")})", destination, tx);
                        await set.ExecuteScalarAsync();
                    }
                }
                await tx.CommitAsync();
            }

            // The rebuilt database takes this database's name.
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(_adminConnection);
            await admin.OpenAsync();
            await ExecuteAsync(admin, $"DROP DATABASE IF EXISTS \"{Name}\" WITH (FORCE)");
            await ExecuteAsync(admin, $"ALTER DATABASE \"{target.Name}\" RENAME TO \"{Name}\"");
        }
        catch
        {
            await target.DisposeAsync();
            throw;
        }
    }

    /// <summary>table → column → NOT NULL without default (generated columns excluded: they are recomputed).</summary>
    private static async Task<Dictionary<string, Dictionary<string, bool>>> ColumnsAsync(NpgsqlConnection connection)
    {
        const string sql = """
            SELECT c.relname, a.attname, a.attnotnull AND NOT a.atthasdef AND a.attidentity = ''
            FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p') AND a.attnum > 0 AND NOT a.attisdropped AND a.attgenerated = ''
            ORDER BY c.relname, a.attnum
            """;
        var result = new Dictionary<string, Dictionary<string, bool>>();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (!result.TryGetValue(reader.GetString(0), out var columns)) result[reader.GetString(0)] = columns = new Dictionary<string, bool>();
            columns[reader.GetString(1)] = reader.GetBoolean(2);
        }
        return result;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var connection = new NpgsqlConnection(_adminConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{Name}\" WITH (FORCE)", connection);
        await command.ExecuteNonQueryAsync();
    }
}
