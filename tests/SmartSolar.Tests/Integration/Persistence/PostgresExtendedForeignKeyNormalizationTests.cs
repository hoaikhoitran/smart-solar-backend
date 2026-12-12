using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SmartSolar.Infrastructure.Persistence;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Integration.Persistence;

/// <summary>
/// Extended normalization migrations <c>TechnicianActorForeignKeyNormalization</c> (9 technician audit-actor FKs → technician_profile(user_id)) and
/// <c>CustomerDomainForeignKeyNormalization</c> (7 customer FKs → customer(user_id), the unique index IX_customer_user_id becoming the unique constraint of
/// the same name) on a real PostgreSQL through the real EF migration chain, plus the refusal of the irreversible LegacySchemaCleanup rollback.
/// Steps down only to TechnicianDomainForeignKeyNormalization / LegacySchemaCleanup. Data is SYNTHETIC.
/// </summary>
public sealed class PostgresExtendedForeignKeyNormalizationTests
{
    private const string TechnicianDomain = "20261204035417_TechnicianDomainForeignKeyNormalization";
    private const string TechnicianActor = "20261204044736_TechnicianActorForeignKeyNormalization";
    private const string CustomerDomain = "20261204044819_CustomerDomainForeignKeyNormalization";

    /// <summary>Every public constraint (definition, comment, validation) and index (definition, validity): the fingerprint compared across Up/Down.</summary>
    private const string CatalogSql = """
        SELECT conrelid::regclass::text || ' ' || conname || ' ' || contype::text || ' ' || pg_get_constraintdef(oid) || ' ' || coalesce(obj_description(oid, 'pg_constraint'), '') || ' ' || convalidated
        FROM pg_constraint WHERE connamespace = 'public'::regnamespace
        UNION ALL
        SELECT 'index ' || indexrelid::regclass::text || ' ' || pg_get_indexdef(indexrelid) || ' ' || indisvalid
        FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE c.relnamespace = 'public'::regnamespace
        ORDER BY 1
        """;

    private const string Counts = """
        SELECT count(*) FILTER (WHERE contype = 'f'),
               count(*) FILTER (WHERE contype = 'f' AND confrelid = 'public.user_account'::regclass),
               count(*) FILTER (WHERE contype = 'f' AND confrelid = 'public.technician_profile'::regclass),
               count(*) FILTER (WHERE contype = 'f' AND confrelid = 'public.customer'::regclass),
               count(*) FILTER (WHERE NOT convalidated),
               (SELECT count(*) FROM pg_indexes WHERE schemaname = 'public')
        FROM pg_constraint WHERE connamespace = 'public'::regnamespace
        """;

    private static async Task<List<string>> RowsAsync(PostgresTestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
            rows.Add(string.Join(" | ", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "∅" : Convert.ToString(reader.GetValue(i)))));
        return rows;
    }

    private static async Task ExecAsync(PostgresTestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task MigrateAsync(PostgresTestDatabase database, string? target = null)
    {
        await using var db = database.NewContext();
        if (target is null) await db.Database.MigrateAsync();
        else await db.GetService<IMigrator>().MigrateAsync(target);
    }

    private static string Names(IEnumerable<string> names) => $"ARRAY[{string.Join(", ", names.Select(n => $"'{n}'"))}]::text[]";

    private static string MarkedCount(ForeignKeyNormalizationCatalog.RetargetPlan plan) => $"""
        SELECT count(*) FROM pg_constraint WHERE conname = ANY ({Names(plan.Keys.Select(k => k.Name))}) AND contype = 'f'
          AND confrelid = 'public.{plan.NewPrincipal}'::regclass AND convalidated AND NOT condeferrable AND confdeltype = 'r' AND confupdtype = 'a'
          AND obj_description(oid, 'pg_constraint') = '{plan.Marker}'
        """;

    [PostgresFact]
    public async Task Up_Down_Up_restores_the_exact_catalog_keeps_every_index_and_continues_every_chain_to_user_account()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(upToMigration: TechnicianDomain);
        var before = await RowsAsync(database, CatalogSql);
        var b = (await RowsAsync(database, Counts)).Single().Split(" | ").Select(int.Parse).ToArray();

        await MigrateAsync(database, CustomerDomain);
        await using (var db = database.NewContext())
        {
            Assert.Equal(["20261208152909_AssetSerialAndOffSiteRepair", .. PostgresTestDatabase.MigrationsAfterAssetSerial], await db.Database.GetPendingMigrationsAsync());   // later migrations are not this test's subject
            Assert.Equal(CustomerDomain, (await db.Database.GetAppliedMigrationsAsync()).Last());
        }
        // 16 constraints moved off user_account (9 to technician_profile, 7 to customer); the total, validation and every index are unchanged.
        Assert.Equal($"{b[0]} | {b[1] - 16} | {b[2] + 9} | {b[3] + 7} | 0 | {b[5]}", (await RowsAsync(database, Counts)).Single());
        Assert.Equal(["9"], await RowsAsync(database, MarkedCount(ForeignKeyNormalizationCatalog.TechnicianActorRetargets)));
        Assert.Equal(["7"], await RowsAsync(database, MarkedCount(ForeignKeyNormalizationCatalog.CustomerRetargets)));
        var after = await RowsAsync(database, CatalogSql);
        Assert.Equal(before.Where(r => r.StartsWith("index ", StringComparison.Ordinal)), after.Where(r => r.StartsWith("index ", StringComparison.Ordinal)));
        // customer(user_id): the same unique index, now also the unique constraint of the same name (marked), and the chain continues to user_account.
        Assert.Equal([$"u | {ForeignKeyNormalizationCatalog.CustomerRetargets.Marker} | CREATE UNIQUE INDEX \"IX_customer_user_id\" ON public.customer USING btree (user_id)"],
            await RowsAsync(database, """
                SELECT k.contype::text || ' | ' || obj_description(k.oid, 'pg_constraint') || ' | ' || pg_get_indexdef(k.conindid)
                FROM pg_constraint k WHERE k.conname = 'IX_customer_user_id' AND k.conrelid = 'public.customer'::regclass
                """));
        Assert.Equal(["user_account | True"], await RowsAsync(database, $"""
            SELECT confrelid::regclass::text, convalidated FROM pg_constraint WHERE conname = '{ForeignKeyNormalizationCatalog.CustomerUserAccountForeignKey}'
            """));
        // A user without a customer row (or without a technician profile) is refused in a retargeted column (23503, constraint name kept).
        await ExecAsync(database, """
            INSERT INTO public.user_account (id, email, full_name, status, created_at, updated_at)
            VALUES ('00000000-0000-0000-0000-0000000000c1', 'fkx-user@example.test', 'Synthetic user', 'ACTIVE', now(), now())
            """);
        var noCustomer = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(database, """
            INSERT INTO public.sales_task (id, task_type, status, customer_user_id, created_at, updated_at, revision)
            VALUES (gen_random_uuid(), 'REPAIR_QUOTATION', 'OPEN', '00000000-0000-0000-0000-0000000000c1', now(), now(), 1)
            """));
        Assert.Equal((PostgresErrorCodes.ForeignKeyViolation, "fk_sales_task_customer"), (noCustomer.SqlState, noCustomer.ConstraintName));
        await using (var db = database.NewContext())
        {
            // The model keeps the same relationships with the new principals; the PostgreSQL create script references them.
            var script = db.Database.GenerateCreateScript();
            Assert.Contains("CONSTRAINT fk_sales_task_customer FOREIGN KEY (customer_user_id) REFERENCES customer (user_id)", script);
            Assert.Contains("CONSTRAINT fk_service_item_reported_by FOREIGN KEY (reported_by_user_id) REFERENCES technician_profile (user_id)", script);
            Assert.Contains("CONSTRAINT \"IX_customer_user_id\" UNIQUE (user_id)", script);
        }
        await ExecAsync(database, "DELETE FROM public.user_account WHERE id = '00000000-0000-0000-0000-0000000000c1'");

        await MigrateAsync(database, TechnicianDomain);
        Assert.Equal(before, await RowsAsync(database, CatalogSql));

        await MigrateAsync(database, CustomerDomain);
        Assert.Equal(after, await RowsAsync(database, CatalogSql));
    }

    [PostgresFact]
    public async Task Guards_refuse_before_any_change_when_a_value_has_no_profile_or_customer_row_and_down_reverts_only_its_own_objects()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(upToMigration: TechnicianDomain);
        var atTechnicianDomain = await RowsAsync(database, CatalogSql);

        // Technician actor without technician_profile (FK triggers bypassed for this synthetic row only; the guard reads the column).
        await ExecAsync(database, """
            INSERT INTO public.user_account (id, email, full_name, status, created_at, updated_at)
            VALUES ('00000000-0000-0000-0000-0000000000e1', 'fkx-actor@example.test', 'Synthetic actor', 'ACTIVE', now(), now());
            SET session_replication_role = replica;
            INSERT INTO public.installation_evidence (id, project_id, round, file_id, added_by_user_id, added_at)
            VALUES ('00000000-0000-0000-0000-0000000000e2', gen_random_uuid(), 1, gen_random_uuid(), '00000000-0000-0000-0000-0000000000e1', now());
            SET session_replication_role = origin;
            """);
        var actor = await Assert.ThrowsAnyAsync<Exception>(() => MigrateAsync(database, TechnicianActor));
        Assert.Contains("TechnicianActorForeignKeyNormalization refused, nothing was changed", actor.ToString());
        Assert.Contains("installation_evidence.added_by_user_id: 1 row(s) reference a user without technician_profile", actor.ToString());
        Assert.Equal(atTechnicianDomain, await RowsAsync(database, CatalogSql));
        await ExecAsync(database, "DELETE FROM public.installation_evidence WHERE id = '00000000-0000-0000-0000-0000000000e2'");
        await MigrateAsync(database, TechnicianActor);
        var atActor = await RowsAsync(database, CatalogSql);

        // Customer FK value without a customer row.
        await ExecAsync(database, """
            INSERT INTO public.sales_task (id, task_type, status, customer_user_id, created_at, updated_at, revision)
            VALUES ('00000000-0000-0000-0000-0000000000e3', 'REPAIR_QUOTATION', 'OPEN', '00000000-0000-0000-0000-0000000000e1', now(), now(), 1)
            """);
        var customer = await Assert.ThrowsAnyAsync<Exception>(() => MigrateAsync(database, CustomerDomain));
        Assert.Contains("CustomerDomainForeignKeyNormalization refused, nothing was changed", customer.ToString());
        Assert.Contains("sales_task.customer_user_id: 1 row(s) reference a user without customer", customer.ToString());
        Assert.Equal(atActor, await RowsAsync(database, CatalogSql));
        await ExecAsync(database, """
            INSERT INTO public.customer (id, user_id) VALUES (gen_random_uuid(), '00000000-0000-0000-0000-0000000000e1')
            """);
        await MigrateAsync(database, CustomerDomain);
        var up = await RowsAsync(database, CatalogSql);

        // The customer row is now referenced: it cannot be deleted (RESTRICT, constraint name kept).
        var delete = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(database,
            "DELETE FROM public.customer WHERE user_id = '00000000-0000-0000-0000-0000000000e1'"));
        Assert.Equal((PostgresErrorCodes.ForeignKeyViolation, "fk_sales_task_customer"), (delete.SqlState, delete.ConstraintName));

        // Down reverts only what it created: an unmarked key or an unmarked retargeted FK refuses the rollback before any change.
        await ExecAsync(database, "COMMENT ON CONSTRAINT \"IX_customer_user_id\" ON public.customer IS NULL");
        var unmarkedKey = await Assert.ThrowsAnyAsync<Exception>(() => MigrateAsync(database, TechnicianActor));
        Assert.Contains("CustomerDomainForeignKeyNormalization Down refused, nothing was changed", unmarkedKey.ToString());
        await ExecAsync(database, $"COMMENT ON CONSTRAINT \"IX_customer_user_id\" ON public.customer IS '{ForeignKeyNormalizationCatalog.CustomerRetargets.Marker}'");
        Assert.Equal(up, await RowsAsync(database, CatalogSql));
        await ExecAsync(database, "COMMENT ON CONSTRAINT fk_service_item_reported_by ON public.service_item IS NULL");
        var unmarkedFk = await Assert.ThrowsAnyAsync<Exception>(() => MigrateAsync(database, TechnicianDomain));
        Assert.Contains("TechnicianActorForeignKeyNormalization Down refused, nothing was changed", unmarkedFk.ToString());
        await ExecAsync(database, $"COMMENT ON CONSTRAINT fk_service_item_reported_by ON public.service_item IS '{ForeignKeyNormalizationCatalog.TechnicianActorRetargets.Marker}'");

        // Interrupted retarget: one build left NOT VALID; the retry completes with the same catalog as a clean run.
        await MigrateAsync(database, TechnicianActor);
        Assert.Equal(atActor, (await RowsAsync(database, CatalogSql)));
        await ExecAsync(database, $"""
            ALTER TABLE public.quotation ADD CONSTRAINT fkrt_quotation_customer_user_id FOREIGN KEY (customer_user_id)
                REFERENCES public.customer (user_id) ON DELETE RESTRICT NOT VALID;
            COMMENT ON CONSTRAINT fkrt_quotation_customer_user_id ON public.quotation IS '{ForeignKeyNormalizationCatalog.CustomerRetargets.Marker}'
            """);
        await MigrateAsync(database, CustomerDomain);
        Assert.Equal(up, await RowsAsync(database, CatalogSql));
    }

    [PostgresFact]
    public async Task The_irreversible_legacy_cleanup_refuses_rollback_before_any_change()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(upToMigration: PostgresTestDatabase.IrreversibleMigration);
        var before = await RowsAsync(database, CatalogSql);

        var refused = await Assert.ThrowsAnyAsync<NotSupportedException>(() => MigrateAsync(database, PostgresTestDatabase.LastReversibleMigration));
        Assert.Contains("LegacySchemaCleanup is irreversible", refused.Message);

        Assert.Equal(before, await RowsAsync(database, CatalogSql));
        await using var db = database.NewContext();
        Assert.Equal(PostgresTestDatabase.IrreversibleMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
    }
}
