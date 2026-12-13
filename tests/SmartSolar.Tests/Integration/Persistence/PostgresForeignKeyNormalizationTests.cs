using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SmartSolar.Infrastructure.Persistence;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Integration.Persistence;

/// <summary>
/// Migrations <c>RedundantForeignKeyReduction</c> (41 single-column FKs covered by composite chains) and <c>TechnicianDomainForeignKeyNormalization</c>
/// (8 technician FKs retargeted to technician_profile) on a real PostgreSQL through the real EF migration chain: Up/Down/Up restores the exact catalog
/// (FK definitions, comments, indexes), guards refuse before any change, interrupted runs complete on retry, and the model keeps every relationship.
/// Steps down only to LegacySchemaCleanup (irreversible). Data is SYNTHETIC.
/// </summary>
public sealed class PostgresForeignKeyNormalizationTests
{
    private const string Legacy = "20261203185505_LegacySchemaCleanup";
    private const string Reduction = "20261204032225_RedundantForeignKeyReduction";
    private const string TechnicianDomain = "20261204035417_TechnicianDomainForeignKeyNormalization";
    private const string TechnicianActor = "20261204044736_TechnicianActorForeignKeyNormalization";
    private const string CustomerDomain = "20261204044819_CustomerDomainForeignKeyNormalization";

    /// <summary>Every public constraint (definition, comment, validation) and index: the fingerprint compared across Up/Down.</summary>
    private const string CatalogSql = """
        SELECT conrelid::regclass::text || ' ' || conname || ' ' || pg_get_constraintdef(oid) || ' ' || coalesce(obj_description(oid, 'pg_constraint'), '') || ' ' || convalidated
        FROM pg_constraint WHERE connamespace = 'public'::regnamespace
        UNION ALL
        SELECT 'index ' || indexrelid::regclass::text || ' ' || pg_get_indexdef(indexrelid) || ' ' || indisvalid
        FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE c.relnamespace = 'public'::regnamespace
        ORDER BY 1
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

    private static string Counts => """
        SELECT count(*) FILTER (WHERE contype = 'f'),
               count(*) FILTER (WHERE contype = 'f' AND confrelid = 'public.user_account'::regclass),
               count(*) FILTER (WHERE contype = 'f' AND confrelid = 'public.technician_profile'::regclass),
               count(*) FILTER (WHERE NOT convalidated)
        FROM pg_constraint WHERE connamespace = 'public'::regnamespace
        """;

    private static string Names(IEnumerable<string> names) => $"ARRAY[{string.Join(", ", names.Select(n => $"'{n}'"))}]::text[]";

    [PostgresFact]
    public async Task Up_Down_Up_restores_the_exact_catalog_and_keeps_every_relationship_in_the_model()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(upToMigration: Legacy);
        var before = await RowsAsync(database, CatalogSql);
        var beforeCounts = await RowsAsync(database, Counts);

        await MigrateAsync(database, TechnicianDomain);
        await using (var db = database.NewContext())
        {
            Assert.Equal([TechnicianActor, CustomerDomain, "20261208152909_AssetSerialAndOffSiteRepair", .. PostgresTestDatabase.MigrationsAfterAssetSerial], await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(TechnicianDomain, (await db.Database.GetAppliedMigrationsAsync()).Last());
            // The model keeps the 41 relationships, marked, except the 7 of the tables FinalSchemaCleanup dropped (2026-12-12); none of them is in the
            // PostgreSQL create script.
            Assert.Equal(34, ForeignKeyNormalizationCatalog.RedundantForeignKeys.Count(k => !ForeignKeyNormalizationCatalog.DroppedTables.Contains(k.Table)));
            Assert.Equal(34, db.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys())
                .Count(fk => fk.FindAnnotation(ForeignKeyNormalizationCatalog.NoDatabaseConstraint) is not null));
            var script = db.Database.GenerateCreateScript();
            Assert.All(ForeignKeyNormalizationCatalog.RedundantForeignKeys, k => Assert.DoesNotContain($"CONSTRAINT {ForeignKeyNormalizationCatalog.Quote(k.Name)} ", script));
        }
        var removed = Names(ForeignKeyNormalizationCatalog.RedundantForeignKeys.Select(k => k.Name));
        Assert.Equal(["0"], await RowsAsync(database, $"SELECT count(*) FROM pg_constraint WHERE conname = ANY ({removed})"));
        var retargeted = Names(ForeignKeyNormalizationCatalog.RetargetedForeignKeys.Select(k => k.Name));
        Assert.Equal(["8"], await RowsAsync(database, $"""
            SELECT count(*) FROM pg_constraint WHERE conname = ANY ({retargeted}) AND confrelid = 'public.technician_profile'::regclass AND convalidated
              AND confdeltype = 'r' AND confupdtype = 'a' AND obj_description(oid, 'pg_constraint') = '{ForeignKeyNormalizationCatalog.RetargetMarker}'
            """));
        var b = beforeCounts.Single().Split(" | ").Select(int.Parse).ToArray();
        Assert.Equal($"{b[0] - 41} | {b[1] - 14} | {b[2] + 8} | 0", (await RowsAsync(database, Counts)).Single());
        // Indexes are untouched.
        Assert.Equal(before.Where(r => r.StartsWith("index ", StringComparison.Ordinal)), (await RowsAsync(database, CatalogSql)).Where(r => r.StartsWith("index ", StringComparison.Ordinal)));
        var after = await RowsAsync(database, CatalogSql);

        await MigrateAsync(database, Legacy);
        Assert.Equal(before, await RowsAsync(database, CatalogSql));

        await MigrateAsync(database, TechnicianDomain);
        Assert.Equal(after, await RowsAsync(database, CatalogSql));
    }

    [PostgresFact]
    public async Task Guards_refuse_before_any_change_and_interrupted_runs_complete_on_retry()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(upToMigration: Legacy);
        var before = await RowsAsync(database, CatalogSql);

        // Reduction guard: a hop of a coverage chain that is not validated stops the migration before anything is dropped.
        await ExecAsync(database, """
            ALTER TABLE public.contract_installment DROP CONSTRAINT fk_contract_installment_contract;
            ALTER TABLE public.contract_installment ADD CONSTRAINT fk_contract_installment_contract FOREIGN KEY (contract_id) REFERENCES public.customer_contract (id) ON DELETE RESTRICT NOT VALID;
            """);
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => MigrateAsync(database, Reduction));
        Assert.Contains("RedundantForeignKeyReduction refused, nothing was dropped", refused.ToString());
        await ExecAsync(database, "ALTER TABLE public.contract_installment VALIDATE CONSTRAINT fk_contract_installment_contract");
        Assert.Equal(before, await RowsAsync(database, CatalogSql));

        // Interrupted reduction (two constraints already dropped): the retry completes.
        await ExecAsync(database, """
            ALTER TABLE public.customer_contract DROP CONSTRAINT "FK_customer_contract_user_account_customer_user_id";
            ALTER TABLE public.installation_equipment_substitution DROP CONSTRAINT "FK_installation_equipment_substitution_installation_project_pr~";
            """);
        await MigrateAsync(database, Reduction);

        // Retarget guard: a technician reference without technician_profile refuses the migration (counted, nothing changed).
        var reduced = await RowsAsync(database, CatalogSql);
        await ExecAsync(database, """
            INSERT INTO public.user_account (id, email, full_name, status, created_at, updated_at)
            VALUES ('00000000-0000-0000-0000-0000000000f1', 'fkn-orphan@example.test', 'Synthetic technician', 'ACTIVE', now(), now());
            INSERT INTO public.technician_schedule_conflict (id, technician_user_id, overrun_kind, overrun_id, overrun_reserved_ends_at, affected_kind, affected_id,
                affected_starts_at, affected_ends_at, status, detected_at, updated_at, revision)
            VALUES (gen_random_uuid(), '00000000-0000-0000-0000-0000000000f1', 'SURVEY_APPOINTMENT', gen_random_uuid(), now(), 'SURVEY_APPOINTMENT', gen_random_uuid(),
                now(), now(), 'OPEN', now(), now(), 1);
            """);
        var orphan = await Assert.ThrowsAnyAsync<Exception>(() => MigrateAsync(database));
        Assert.Contains("technician_schedule_conflict.technician_user_id: 1 row(s) reference a user without technician_profile", orphan.ToString());
        Assert.Equal(reduced, await RowsAsync(database, CatalogSql));
        await ExecAsync(database, """
            INSERT INTO public.technician_profile (user_id, is_scheduling_active, has_custom_working_schedule, created_at, updated_at)
            VALUES ('00000000-0000-0000-0000-0000000000f1', true, false, now(), now());
            """);

        // Interrupted retarget: one build left NOT VALID, one constraint already swapped; the retry completes with the same catalog as a clean run.
        await ExecAsync(database, $"""
            ALTER TABLE public.service_visit ADD CONSTRAINT fkrt_service_visit_technician_user_id FOREIGN KEY (technician_user_id)
                REFERENCES public.technician_profile (user_id) ON DELETE RESTRICT NOT VALID;
            COMMENT ON CONSTRAINT fkrt_service_visit_technician_user_id ON public.service_visit IS '{ForeignKeyNormalizationCatalog.RetargetMarker}';
            ALTER TABLE public.cross_zone_authorization DROP CONSTRAINT "FK_cross_zone_authorization_user_account_technician_user_id";
            ALTER TABLE public.cross_zone_authorization ADD CONSTRAINT "FK_cross_zone_authorization_user_account_technician_user_id"
                FOREIGN KEY (technician_user_id) REFERENCES public.technician_profile (user_id) ON DELETE RESTRICT;
            COMMENT ON CONSTRAINT "FK_cross_zone_authorization_user_account_technician_user_id" ON public.cross_zone_authorization IS '{ForeignKeyNormalizationCatalog.RetargetMarker}';
            """);
        await MigrateAsync(database, TechnicianDomain);
        var up = await RowsAsync(database, CatalogSql);
        Assert.Equal(["0"], await RowsAsync(database, "SELECT count(*) FROM pg_constraint WHERE conname LIKE 'fkrt\\_%' OR NOT convalidated"));

        // A referenced profile cannot be deleted (the retargeted constraint keeps its name).
        var delete = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(database,
            "DELETE FROM public.technician_profile WHERE user_id = '00000000-0000-0000-0000-0000000000f1'"));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, delete.SqlState);
        Assert.Equal("fk_technician_schedule_conflict_technician", delete.ConstraintName);

        // Down reverts only constraints this migration created: an unmarked retargeted constraint refuses the rollback before any change.
        await ExecAsync(database, "COMMENT ON CONSTRAINT fk_service_visit_technician ON public.service_visit IS NULL");
        var unmarked = await Assert.ThrowsAnyAsync<Exception>(() => MigrateAsync(database, Reduction));
        Assert.Contains("TechnicianDomainForeignKeyNormalization Down refused, nothing was changed", unmarked.ToString());
        await ExecAsync(database, $"COMMENT ON CONSTRAINT fk_service_visit_technician ON public.service_visit IS '{ForeignKeyNormalizationCatalog.RetargetMarker}'");
        Assert.Equal(up, await RowsAsync(database, CatalogSql));

        // Reduction Down refuses when an object with one of the names has another definition, then completes once it is removed.
        await MigrateAsync(database, Reduction);
        await ExecAsync(database, "ALTER TABLE public.service_request ADD CONSTRAINT fk_service_request_project FOREIGN KEY (project_id) REFERENCES public.installation_project (id) ON DELETE CASCADE");
        var conflict = await Assert.ThrowsAnyAsync<Exception>(() => MigrateAsync(database, Legacy));
        Assert.Contains("RedundantForeignKeyReduction Down refused, nothing was changed", conflict.ToString());
        await ExecAsync(database, "ALTER TABLE public.service_request DROP CONSTRAINT fk_service_request_project");
        await MigrateAsync(database, Legacy);
        Assert.Equal(before, await RowsAsync(database, CatalogSql));
    }

    /// <summary>
    /// Review findings: (1) the two technician_appointment columns stay on user_account, but onsite_survey_report and technician_schedule_conflict
    /// receive their values, so a non-cancelled appointment held by a user without technician_profile refuses the retarget; a cancelled one does not.
    /// (2) Every hop of every coverage chain stays a validated, immediate FK at head (the composites EF cannot see).
    /// </summary>
    [PostgresFact]
    public async Task Retarget_refuses_open_appointments_held_without_profile_and_every_coverage_hop_is_present_at_head()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(upToMigration: Legacy);
        await MigrateAsync(database, Reduction);
        var reduced = await RowsAsync(database, CatalogSql);

        // Synthetic rows only; FK triggers are bypassed for this one insert so no survey chain is needed (the guard reads the table, not the chain).
        await ExecAsync(database, """
            INSERT INTO public.user_account (id, email, full_name, status, created_at, updated_at)
            VALUES ('00000000-0000-0000-0000-0000000000f2', 'fkn-holder@example.test', 'Synthetic holder', 'ACTIVE', now(), now());
            SET session_replication_role = replica;
            INSERT INTO public.technician_appointment (id, appointment_type, survey_request_id, property_site_id, starts_at, ends_at, reserved_technician_user_id,
                status, booked_by_user_id, booked_at, created_at, updated_at, revision)
            VALUES ('00000000-0000-0000-0000-0000000000a1', 'PRE_SURVEY', gen_random_uuid(), gen_random_uuid(), now() + interval '1 day',
                now() + interval '1 day 90 minutes', '00000000-0000-0000-0000-0000000000f2', 'PENDING_ACCEPTANCE',
                '00000000-0000-0000-0000-0000000000f2', now(), now(), now(), 1);
            SET session_replication_role = origin;
            """);
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => MigrateAsync(database));
        Assert.Contains("technician_appointment: 1 non-cancelled appointment(s) held by a user without technician_profile", refused.ToString());
        Assert.Equal(reduced, await RowsAsync(database, CatalogSql));

        // A cancelled appointment is history only: the retarget proceeds.
        await ExecAsync(database, """
            UPDATE public.technician_appointment SET status = 'CANCELLED', cancelled_at = now() WHERE id = '00000000-0000-0000-0000-0000000000a1'
            """);
        await MigrateAsync(database);

        // Hops on the tables FinalSchemaCleanup (2026-12-12) dropped went with their tables.
        var hops = ForeignKeyNormalizationCatalog.RedundantForeignKeys.SelectMany(k => k.Coverage)
            .Where(h => !ForeignKeyNormalizationCatalog.DroppedTables.Contains(h.Table)).Select(h => (h.Table, h.Constraint)).Distinct().ToList();
        Assert.NotEmpty(hops);
        foreach (var (table, constraint) in hops)
            Assert.Equal(["1"], await RowsAsync(database, $"""
                SELECT count(*) FROM pg_constraint
                WHERE conname = '{constraint}' AND conrelid = 'public.{table}'::regclass AND contype = 'f' AND convalidated AND NOT condeferrable
                """));
    }
}
