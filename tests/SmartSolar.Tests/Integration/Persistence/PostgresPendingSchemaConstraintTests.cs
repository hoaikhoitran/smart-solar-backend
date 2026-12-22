using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.PostgresRace;
using static SmartSolar.Tests.TestSupport.SchedulingTestContext;

namespace SmartSolar.Tests.Integration.Persistence;

/// <summary>
/// Every EF migration applied to a disposable local PostgreSQL database: the catalog must contain exactly the current EF
/// model's constraints (so the migrations and the model never drift), and PostgreSQL must enforce them.
/// </summary>
public sealed class PostgresPendingSchemaConstraintTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed record ModelForeignKey(string Table, string Columns, string Principal, char DeleteRule);

    private static readonly Dictionary<string, string> PairedColumns = new()
    {
        ["technician_appointment.assigned_technician_user_id"] = "reserved_technician_user_id",
        ["technician_appointment.reserved_technician_user_id"] = "assigned_technician_user_id",
    };

    /// <summary>Text foreign keys (official catalog codes): a well-formed code that no principal row has, so only the FK can reject it.</summary>
    private static readonly Dictionary<string, string> MissingCodeValues = new()
    {
        ["administrative_commune.province_code"] = "'99'",
        ["administrative_legacy_commune_map.commune_code"] = "'99999'",
        ["operational_zone_commune.commune_code"] = "'99999'",
    };

    private static IReadOnlyList<ModelForeignKey> ModelForeignKeys()
        => PendingSchemaScript.ModelEntityTypes().SelectMany(e =>
        {
            var table = e.GetTableName()!;
            var store = StoreObjectIdentifier.Table(table, e.GetSchema());
            return e.GetForeignKeys().Select(fk => new ModelForeignKey(table, string.Join(",", fk.Properties.Select(p => p.GetColumnName(store))),
                fk.PrincipalEntityType.GetTableName()!, fk.DeleteBehavior switch { DeleteBehavior.Cascade => 'c', DeleteBehavior.Restrict => 'r', DeleteBehavior.SetNull => 'n', _ => 'a' }));
        }).ToList();

    /// <summary>Model FKs marked <c>NoDatabaseConstraint</c> (enforced in PostgreSQL by their covering composite chain).</summary>
    private static IReadOnlyList<ModelForeignKey> AnnotatedModelForeignKeys()
        => PendingSchemaScript.ModelEntityTypes().SelectMany(e =>
        {
            var table = e.GetTableName()!;
            var store = StoreObjectIdentifier.Table(table, e.GetSchema());
            return e.GetForeignKeys().Where(fk => fk.FindAnnotation(SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog.NoDatabaseConstraint) is not null)
                .Select(fk => new ModelForeignKey(table, string.Join(",", fk.Properties.Select(p => p.GetColumnName(store))), fk.PrincipalEntityType.GetTableName()!,
                    fk.DeleteBehavior switch { DeleteBehavior.Cascade => 'c', DeleteBehavior.Restrict => 'r', DeleteBehavior.SetNull => 'n', _ => 'a' }));
        }).ToList();

    private static async Task<List<T>> QueryAsync<T>(PostgresTestDatabase database, string sql, Func<NpgsqlDataReader, T> map, params object[] args)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var arg in args) command.Parameters.Add(new NpgsqlParameter { Value = arg });
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync()) rows.Add(map(reader));
        return rows;
    }

    /// <summary>Runs <paramref name="sql"/> in a transaction that is always rolled back; returns the SQLSTATE (null on success).</summary>
    private static async Task<string?> TryInRolledBackTransactionAsync(PostgresTestDatabase database, string sql)
        => (await TryWithConstraintInRolledBackTransactionAsync(database, sql)).SqlState;

    /// <summary>As <see cref="TryInRolledBackTransactionAsync"/>, plus the name of the violated constraint.</summary>
    private static async Task<(string? SqlState, string? Constraint)> TryWithConstraintInRolledBackTransactionAsync(PostgresTestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        try
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync();
            return (null, null);
        }
        catch (PostgresException ex)
        {
            return (ex.SqlState, ex.ConstraintName);
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    /// <summary>
    /// Covered columns where another immediate composite FK over the same column is checked before the first hop when only that column changes
    /// (PostgreSQL fires the RI triggers in constraint-name order). Pinned exactly; every other covered column must be rejected by its first hop.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> FirstCheckedComposite = new Dictionary<string, string>
    {
        // service_request(id, project_id) is the referenced key of installed_asset(service_request_id, project_id): changing project_id of a request
        // that an asset names is rejected by that composite (NO ACTION on the referenced side) before fk_service_request_project_owner.
        ["service_request.project_id"] = "fk_installed_asset_service_request_project",
        // customer_contract(id, customer_user_id, survey_request_id) is the referenced key of installation_project's contract-owner composite.
        ["customer_contract.customer_user_id"] = "fk_installation_project_contract_owner",
        ["customer_contract.survey_request_id"] = "fk_installation_project_contract_owner",
        // installation_project(id, contract_id) is referenced by installation_equipment_substitution; (id, customer_user_id, property_site_id) by
        // service_request; and survey_request_id is also a column of the project's own contract-owner composite (checked first).
        ["installation_project.contract_id"] = "fk_installation_equipment_substitution_project_contract",
        ["installation_project.customer_user_id"] = "fk_service_request_project_owner",
        ["installation_project.property_site_id"] = "fk_service_request_project_owner",
        ["installation_project.survey_request_id"] = "fk_installation_project_contract_owner",
        // onsite_survey_report(survey_request_id, id) is referenced by quotation; technician_appointment(id, survey_request_id) by onsite_survey_report.
        ["onsite_survey_report.survey_request_id"] = "fk_quotation_survey_report",
        ["technician_appointment.survey_request_id"] = "fk_onsite_survey_report_appointment_survey",
    };

    [PostgresFact]
    public async Task Catalog_contains_every_foreign_key_check_unique_index_and_the_exclusion_constraint_of_the_model()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
        var tables = PendingSchemaScript.ModelTables().ToArray();

        var actual = await QueryAsync(database, """
            SELECT c.conrelid::regclass::text, c.confrelid::regclass::text, c.confdeltype::text,
                   (SELECT string_agg(a.attname, ',' ORDER BY array_position(c.conkey, a.attnum)) FROM pg_attribute a
                     WHERE a.attrelid = c.conrelid AND a.attnum = ANY (c.conkey))
            FROM pg_constraint c WHERE c.contype = 'f' AND c.conrelid::regclass::text = ANY ($1)
            """, r => new ModelForeignKey(r.GetString(0), r.GetString(3), r.GetString(1), r.GetString(2)[0]), (object)tables);
        // LegacySchemaCleanup removed the legacy service_area_id columns (and service_area itself) with their FKs.
        Assert.DoesNotContain(actual, k => k.Principal == "service_area");
        var legacyColumns = await QueryAsync(database, """
            SELECT count(*)::int FROM information_schema.columns WHERE table_schema = 'public' AND table_name || '.' || column_name = ANY ($1)
            """, r => r.GetInt32(0), (object)PendingSchemaScript.RetainedLegacyForeignKeyColumns.ToArray());
        Assert.Equal([0], legacyColumns);
        // AfterSalesServices manual SQL: a CONTRACT payment line names its own checkout's contract (a composite key EF cannot model
        // over the nullable contract_id), backed by the unique constraint ux_payment_attempt_id_contract.
        var manualKey = new ModelForeignKey("payment_attempt_item", "payment_attempt_id,contract_id", "payment_attempt", 'r');
        Assert.Contains(manualKey, actual);
        actual = actual.Where(k => k != manualKey).ToList();
        // DatabaseIntegrityHardening manual SQL: the 26 cross-entity composite FKs (NO ACTION; three are DEFERRABLE), not part of the EF model.
        // FinalSchemaCleanup (2026-12-12) dropped the tables of 4 of them (contract_collection_case, cash_receipt_submission) with their FKs.
        var hardeningKeys = SmartSolar.Infrastructure.Persistence.IntegrityHardeningCatalog.ForeignKeys
            .Where(f => !SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog.DroppedTables.Contains(f.Table))
            .Select(f => new ModelForeignKey(f.Table, string.Join(",", f.Columns), f.Principal, 'a')).ToList();
        Assert.Equal(22, hardeningKeys.Count);
        Assert.All(hardeningKeys, k => Assert.Contains(k, actual));
        actual = actual.Where(k => !hardeningKeys.Contains(k)).ToList();
        // ForeignKeyNormalization: the 41 redundant single-column FKs stay in the EF model, marked NoDatabaseConstraint, and must be ABSENT from
        // the database; every hop of their coverage chain (validated, immediate composite or single FKs) must be present instead.
        // The FKs of the tables FinalSchemaCleanup dropped stay catalogued for the historical migrations and are skipped here (gone with their table).
        Assert.Equal(41, SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog.RedundantForeignKeys.Count);
        static bool Kept(string table) => !SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog.DroppedTables.Contains(table);
        var normalization = SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog.RedundantForeignKeys
            .Where(k => Kept(k.Table)).Select(k => k with { Coverage = k.Coverage.Where(h => Kept(h.Table)).ToArray() }).ToList();
        var withoutConstraint = normalization.Select(k => new ModelForeignKey(k.Table, k.Column, k.Principal, 'r')).ToList();
        Assert.Equal(withoutConstraint.OrderBy(k => k.ToString()), AnnotatedModelForeignKeys().OrderBy(k => k.ToString()));
        // ReplacementSurveyReuse (2026-12-21) restores one of them as a database FK (raw SQL; the model keeps it marked NoDatabaseConstraint): its coverage
        // chain runs through the report's appointment composite, which MATCH SIMPLE skips for a reused survey report without an appointment.
        var restored = new ModelForeignKey("onsite_survey_report", "survey_request_id", "survey_request", 'r');
        Assert.Contains(restored, withoutConstraint);
        Assert.Contains(restored, actual);
        actual = actual.Where(k => k != restored).ToList();
        Assert.All(withoutConstraint, k => Assert.DoesNotContain(k, actual));
        var enforcingHops = await QueryAsync(database, "SELECT conname FROM pg_constraint WHERE contype = 'f' AND convalidated AND NOT condeferrable", r => r.GetString(0));
        Assert.All(normalization.SelectMany(k => k.Coverage), hop => Assert.Contains(hop.Constraint, enforcingHops));
        // Exact coverage: every hop is the named FK of its table, validated and immediate, whose ordered column list maps the hop column to the
        // hop's principal column of the hop's principal table. A hop retargeted later by an extended normalization migration points to the plan's
        // principal (user_id), which itself continues to user_account(id).
        var plans = new[] { SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog.TechnicianActorRetargets,
            SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog.CustomerRetargets };
        foreach (var hop in normalization.SelectMany(k => k.Coverage).Distinct())
        {
            var plan = plans.SingleOrDefault(p => p.Keys.Any(r => r.Name == hop.Constraint));
            var (principal, principalColumn) = plan is null ? (hop.Principal, hop.PrincipalColumn) : (plan.NewPrincipal, "user_id");
            Assert.Equal([$"{principal}.{principalColumn}"], await QueryAsync(database, $"""
                SELECT k.confrelid::regclass::text || '.' || pa.attname FROM pg_constraint k
                JOIN pg_attribute ca ON ca.attrelid = k.conrelid AND ca.attname = '{hop.Column}'
                JOIN LATERAL (SELECT k.confkey[array_position(k.conkey, ca.attnum)] AS pnum) m ON true
                JOIN pg_attribute pa ON pa.attrelid = k.confrelid AND pa.attnum = m.pnum
                WHERE k.conname = '{hop.Constraint}' AND k.conrelid = 'public.{hop.Table}'::regclass AND k.contype = 'f' AND k.convalidated AND NOT k.condeferrable
                """, r => r.GetString(0)));
            if (plan is not null)
                Assert.Equal(["user_account.id"], await QueryAsync(database, $"""
                    SELECT k.confrelid::regclass::text || '.' || pa.attname FROM pg_constraint k
                    JOIN pg_attribute pa ON pa.attrelid = k.confrelid AND pa.attnum = k.confkey[1]
                    WHERE k.conrelid = 'public.{plan.NewPrincipal}'::regclass AND k.contype = 'f' AND k.convalidated AND NOT k.condeferrable
                      AND k.conkey = ARRAY[(SELECT attnum FROM pg_attribute WHERE attrelid = 'public.{plan.NewPrincipal}'::regclass AND attname = 'user_id')]::smallint[]
                    """, r => r.GetString(0)));
        }
        var expected = ModelForeignKeys().Where(k => !withoutConstraint.Contains(k)).ToList();
        Assert.True(expected.Count >= 100, $"Expected the model's foreign keys to be enumerated, got {expected.Count}.");
        Assert.Equal(expected.OrderBy(k => k.ToString()), actual.OrderBy(k => k.ToString()));

        var checks = await QueryAsync(database, "SELECT conname FROM pg_constraint WHERE contype = 'c' AND conrelid::regclass::text = ANY ($1)", r => r.GetString(0), (object)tables);
        var modelChecks = PendingSchemaScript.ModelEntityTypes().SelectMany(e => e.GetCheckConstraints()).Select(c => c.Name!).ToList();
        Assert.NotEmpty(modelChecks);
        Assert.Equal(modelChecks.Order(), checks.Order());

        var uniques = await QueryAsync(database, """
            SELECT i.relname FROM pg_index x JOIN pg_class i ON i.oid = x.indexrelid
            WHERE x.indisunique AND NOT x.indisprimary AND x.indrelid::regclass::text = ANY ($1)
            """, r => r.GetString(0), (object)tables);
        // Unique indexes plus alternate keys (unique constraints are backed by unique indexes in PostgreSQL).
        var modelUniques = PendingSchemaScript.ModelEntityTypes().SelectMany(e =>
        {
            var store = StoreObjectIdentifier.Table(e.GetTableName()!, e.GetSchema());
            return e.GetIndexes().Where(i => i.IsUnique).Select(i => i.GetDatabaseName(store)!)
                .Concat(e.GetKeys().Where(k => !k.IsPrimaryKey()).Select(k => k.GetName(store)!));
        }).ToList();
        // Plus the 16 parent keys of DatabaseIntegrityHardening (targets of its composite FKs).
        Assert.Equal(modelUniques.Append("ux_payment_attempt_id_contract")
            .Concat(SmartSolar.Infrastructure.Persistence.IntegrityHardeningCatalog.Keys.Select(k => k.Name)).Order(), uniques.Order());

        // Survey appointments and current installation assignments (plus the retained, no longer written shift table).
        var exclusion = await QueryAsync(database, "SELECT conname FROM pg_constraint WHERE contype = 'x' ORDER BY conname", r => r.GetString(0));
        // ... and (Flow 3) overlapping terms of one package kind for one installation contract.
        // (installation_shift_assignment and its exclusion constraint were removed by LegacySchemaCleanup.)
        Assert.Equal(["ex_installation_assignment_no_overlap", "ex_service_subscription_no_overlap", "ex_technician_appointment_no_overlap"], exclusion);
        // The obsolete tables retained until the approved cleanup are gone since LegacySchemaCleanup (service-area tables included).
        var retained = await QueryAsync(database, "SELECT to_regclass(t) IS NOT NULL FROM unnest($1::text[]) t", r => r.GetBoolean(0),
            (object)PendingSchemaScript.RetainedObsoleteTables.Concat(PendingSchemaScript.RetainedServiceAreaTables).ToArray());
        Assert.Equal(PendingSchemaScript.RetainedObsoleteTables.Count + PendingSchemaScript.RetainedServiceAreaTables.Count, retained.Count);
        Assert.All(retained, Assert.False);
    }

    [PostgresFact]
    public async Task PostgreSQL_enforces_every_foreign_key_restricts_deletes_and_rejects_invalid_checks()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
        await using var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext());
        // A realistic graph: Flow 1 → on-site survey → quotation → signed and paid contract → scheduled installation.
        var (paid, project, leader, _) = await InstallationTests.ScheduledAsync(ctx);
        await PopulateEveryTableAsync(ctx, paid, project.ProjectId, leader);

        var enforced = 0;
        var enforcedByCoverage = 0;
        var coverageMismatches = new List<string>();
        var skippedEmpty = new List<string>();
        // FKs without a PostgreSQL constraint (ForeignKeyNormalizationCatalog) are exercised like the others: the orphan value must be rejected
        // with 23503 by a validated, immediate composite FK over that column: the first hop of the coverage chain, or another composite that
        // involves the column and fires first (as child, or as referenced key, e.g. installed_asset -> service_request(id, project_id)).
        var coveredBy = SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog.RedundantForeignKeys
            .ToDictionary(k => $"{k.Table}.{k.Column}", k => k.Coverage[0].Constraint);
        var compositesByColumn = (await QueryAsync(database, """
            SELECT k.conrelid::regclass::text || '.' || a.attname, k.conname FROM pg_constraint k
            JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = ANY (k.conkey)
            WHERE k.contype = 'f' AND k.convalidated AND NOT k.condeferrable AND array_length(k.conkey, 1) > 1
            UNION
            SELECT k.confrelid::regclass::text || '.' || a.attname, k.conname FROM pg_constraint k
            JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = ANY (k.confkey)
            WHERE k.contype = 'f' AND k.convalidated AND NOT k.condeferrable AND array_length(k.confkey, 1) > 1
            """, r => (Column: r.GetString(0), Constraint: r.GetString(1)))).ToLookup(x => x.Column, x => x.Constraint);
        foreach (var fk in ModelForeignKeys().Where(k => !k.Columns.Contains(',')))
        {
            var hasRow = (await QueryAsync(database, $"SELECT EXISTS (SELECT 1 FROM {fk.Table} WHERE {fk.Columns} IS NOT NULL)", r => r.GetBoolean(0)))[0];
            if (!hasRow) { skippedEmpty.Add($"{fk.Table}.{fk.Columns}"); continue; }
            // Columns a check constraint keeps equal (confirmed technician == capacity holder) are changed together, so
            // only the foreign key can reject the row.
            var set = PairedColumns.TryGetValue($"{fk.Table}.{fk.Columns}", out var paired)
                ? $"{fk.Columns} = x.v, {paired} = x.v FROM (SELECT gen_random_uuid() AS v) x"
                : $"{fk.Columns} = {MissingCodeValues.GetValueOrDefault($"{fk.Table}.{fk.Columns}", "gen_random_uuid()")}";
            var (state, violated) = await TryWithConstraintInRolledBackTransactionAsync(database,
                $"UPDATE {fk.Table} SET {set} WHERE {fk.Table}.ctid = (SELECT ctid FROM {fk.Table} WHERE {fk.Columns} IS NOT NULL LIMIT 1)");
            Assert.True(state == PostgresErrorCodes.ForeignKeyViolation, $"{fk.Table}.{fk.Columns} → {fk.Principal}: expected 23503, got {state ?? "success"}");
            if (coveredBy.TryGetValue($"{fk.Table}.{fk.Columns}", out var hop))
            {
                // Exactly the first hop of the coverage chain, or the one composite pinned below that PostgreSQL checks first for this column.
                var expectedConstraint = FirstCheckedComposite.GetValueOrDefault($"{fk.Table}.{fk.Columns}", hop);
                Assert.Contains(expectedConstraint, compositesByColumn[$"{fk.Table}.{fk.Columns}"]);
                if (violated != expectedConstraint)
                    coverageMismatches.Add($"{fk.Table}.{fk.Columns}: expected rejection by {expectedConstraint} (coverage starts with {hop}), got {violated}");
                enforcedByCoverage++;
            }
            enforced++;
        }
        Assert.True(coverageMismatches.Count == 0, string.Join("\n", coverageMismatches));
        output.WriteLine($"Foreign keys violated and rejected: {enforced} (of which by a covering composite chain: {enforcedByCoverage}); not exercised (no rows in the scenario): {string.Join(", ", skippedEmpty)}");
        // The Installation Flow + knowledge-base graph is fully populated by the scenario, so every one of its foreign keys
        // must be exercised. Tables outside that scenario (identity, catalog, zones, RAG settings, ...) are covered
        // by the catalog test, which proves each foreign key exists with its exact columns, principal and delete rule.
        var scenarioGaps = skippedEmpty.Where(c => PendingSchemaScript.InstallationWorkflowMigrationTables.Contains(c[..c.IndexOf('.')])).ToList();
        // Columns only a Business V3/V4 contract fills (its frozen warranty schedule, e.g. installed_asset.contract_warranty_item_id) are exercised the same
        // way on a second database holding such a contract — finalized, signed by the customer, countersigned by the Manager, deposit paid, installed with
        // the production wiring — so the first-checked composites pinned for the scenario above stay deterministic.
        if (scenarioGaps.Count > 0)
        {
            await using var v4Database = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
            await using var v4 = InstallationWorkflowTestContext.CreateOn(v4Database.NewContext());
            v4.InstallationsAsInProduction = true;
            var flow = await PaymentPlanFlow.AgreedAsync(v4);
            var v4Project = await PaymentPlanFlow.CompletionReportedAsync(v4, flow);
            Assert.Contains(await v4.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == v4Project).Select(a => a.ContractWarrantyItemId).ToListAsync(),
                id => id is not null);
            foreach (var gap in scenarioGaps.ToList())
            {
                var (table, column) = (gap[..gap.IndexOf('.')], gap[(gap.IndexOf('.') + 1)..]);
                if (!(await QueryAsync(v4Database, $"SELECT EXISTS (SELECT 1 FROM {table} WHERE {column} IS NOT NULL)", r => r.GetBoolean(0)))[0]) continue;
                var (state, _) = await TryWithConstraintInRolledBackTransactionAsync(v4Database,
                    $"UPDATE {table} SET {column} = gen_random_uuid() WHERE {table}.ctid = (SELECT ctid FROM {table} WHERE {column} IS NOT NULL LIMIT 1)");
                Assert.True(state == PostgresErrorCodes.ForeignKeyViolation, $"{gap}: expected 23503, got {state ?? "success"}");
                scenarioGaps.Remove(gap);
                enforced++;
            }
        }
        Assert.True(scenarioGaps.Count == 0, $"Only {enforced} foreign keys exercised; empty in the scenario: {string.Join(", ", scenarioGaps)}");
        Assert.True(enforced >= 90, $"Only {enforced} foreign keys exercised.");

        // Composite FKs: a document cannot point at a missing version or at another document's version.
        var otherVersion = (await QueryAsync(database, "SELECT v.id FROM knowledge_document_version v JOIN knowledge_document d ON d.id <> v.document_id LIMIT 1",
            r => r.GetGuid(0))).FirstOrDefault();
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await TryInRolledBackTransactionAsync(database,
            "UPDATE knowledge_document SET latest_version_id = gen_random_uuid()"));
        if (otherVersion != Guid.Empty)
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await TryInRolledBackTransactionAsync(database,
                $"UPDATE knowledge_document SET published_version_id = '{otherVersion}', status = 'PUBLISHED' WHERE id <> (SELECT document_id FROM knowledge_document_version WHERE id = '{otherVersion}')"));
        // A VERIFIED file must carry a lowercase SHA-256.
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryInRolledBackTransactionAsync(database,
            "UPDATE file_reference SET verified_checksum_sha256 = NULL WHERE status = 'VERIFIED'"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryInRolledBackTransactionAsync(database,
            "UPDATE file_reference SET verified_checksum_sha256 = upper(verified_checksum_sha256) WHERE status = 'VERIFIED'"));

        // RESTRICT: a project with assignments, evidence, assets, acceptances and events cannot be deleted.
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await TryInRolledBackTransactionAsync(database, $"DELETE FROM installation_project WHERE id = '{project.ProjectId}'"));
        // CHECK constraints.
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryInRolledBackTransactionAsync(database,
            $"UPDATE installation_assignment SET ends_at = starts_at WHERE technician_user_id = '{leader}'"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryInRolledBackTransactionAsync(database, "UPDATE payment_attempt SET status = 'SOMETHING'"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryInRolledBackTransactionAsync(database, "UPDATE installation_project SET status = 'DONE'"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryInRolledBackTransactionAsync(database, "UPDATE technician_appointment SET status = 'ACKNOWLEDGED'"));
        // UNIQUE: one current (PENDING/ACCEPTED) responsible technician per project.
        static string PendingAssignment(Guid projectId, Guid technician, string startsAt, string endsAt) => $"""
            INSERT INTO installation_assignment (id, project_id, technician_user_id, starts_at, ends_at, status, assigned_by_user_id, assigned_at)
            SELECT gen_random_uuid(), '{projectId}', '{technician}', timestamptz '{startsAt}', timestamptz '{endsAt}', 'PENDING', manager_user_id, now()
            FROM installation_project WHERE id = '{projectId}';
            """;
        Assert.Equal(PostgresErrorCodes.UniqueViolation, await TryInRolledBackTransactionAsync(database,
            PendingAssignment(project.ProjectId, leader, "2030-01-07 08:00+07", "2030-01-07 12:00+07")
            + PendingAssignment(project.ProjectId, leader, "2030-01-09 08:00+07", "2030-01-09 12:00+07")));
        // Exclusion: one technician never holds two overlapping current installation assignments (unique index lifted
        // inside the rolled-back transaction so only the exclusion constraint can reject the second row).
        Assert.Equal(PostgresErrorCodes.ExclusionViolation, await TryInRolledBackTransactionAsync(database,
            "DROP INDEX ux_installation_assignment_current;"
            + PendingAssignment(project.ProjectId, leader, "2030-01-07 08:00+07", "2030-01-07 12:00+07")
            + PendingAssignment(project.ProjectId, leader, "2030-01-07 11:00+07", "2030-01-07 15:00+07")));
    }

    [PostgresFact]
    public async Task A_failure_inside_the_schedule_confirmation_rolls_back_every_row()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
        await using var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext());
        var paid = await InstallationTests.PaidContractAsync(ctx);
        var leader = await ctx.Scheduling.SeedTechnicianAsync("Leader", BinhTan);
        var project = (await ctx.Installations().CreateProjectAsync(paid.ManagerId, paid.ContractId, None)).Value!;
        // Simulate a crash after the project row is updated but before the new assignment is saved.
        await using (var db = database.NewContext())
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION test_fail_assignment_insert() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'simulated failure'; END $$;
                CREATE TRIGGER test_fail_assignment_insert BEFORE INSERT ON installation_assignment FOR EACH ROW EXECUTE FUNCTION test_fail_assignment_insert();
                """);
        }

        await using (var db = database.NewContext())
            await Assert.ThrowsAnyAsync<Exception>(() => ctx.Installations(db).AssignAsync(paid.ManagerId, project.ProjectId,
                new AssignTechnicianInput(leader.Id, At(8, 0, Day.AddDays(1)), At(12, 0, Day.AddDays(2)), null, project.Revision), None));

        await using var check = database.NewContext();
        Assert.Equal(0, await check.InstallationAssignments.CountAsync(a => a.ProjectId == project.ProjectId));
        Assert.Equal(0, await check.InstallationEvents.CountAsync(e => e.ProjectId == project.ProjectId && e.EventType == InstallationEventTypes.TechnicianAssigned));
        var stored = await check.InstallationProjects.SingleAsync(p => p.Id == project.ProjectId);
        Assert.Equal(InstallationStatuses.PendingAssignment, stored.Status);
        Assert.Equal(project.Revision, stored.Revision);
    }

    /// <summary>Drives the installation to handover (checklist, evidence, assets, acceptance) and asks the knowledge base one question.</summary>
    private static async Task PopulateEveryTableAsync(InstallationWorkflowTestContext ctx, InstallationTests.Paid paid, Guid projectId, Guid leader)
    {
        var installs = ctx.Installations();
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId);

        ctx.Clock.Now = At(8, 30, Day.AddDays(1)).ToUniversalTime();
        Assert.True((await installs.StartProjectAsync(leader, projectId, None)).Succeeded);
        await InstallationTests.AddCompletionEvidenceAsync(ctx, projectId, leader);
        Assert.True((await InstallationTests.RegisterPanelAndInverterAsync(ctx, projectId, leader)).Succeeded);
        // A damaged contracted panel is replaced on site by another unit of the same contracted product (a different serial is fine; another product is
        // refused since 2026-12-14): the existing removal, then the registration of the new unit.
        var contracted = await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == projectId && a.AssetType == "PANEL").OrderBy(a => a.SerialNumber).FirstAsync();
        var panelProduct = await ctx.Db.Products.AsNoTracking().SingleAsync(p => p.Id == contracted.ProductId);
        var beforeRemoval = (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Revision;
        Assert.True((await installs.RemoveAssetAsync(leader, projectId, contracted.Id, beforeRemoval, "Damaged during mounting, replaced by another unit", None)).Succeeded);
        Assert.True((await installs.RegisterAssetsAsync(leader, projectId,
            [new AssetInput("PANEL", panelProduct.Id, panelProduct.Brand!, panelProduct.Model!, "JK-CATALOG-001", "R2-C1", null)], None)).Succeeded);
        // The equipment-substitution tables keep historical rows (approvals made before 2026-12-14, history only): one is seeded for the data shape.
        var fingerprint = (await installs.GetForManagerAsync(projectId, None)).Value!.Equipment!.Fingerprint;
        var historical = await HistoricalSubstitution.SeedAsync(ctx, projectId, paid.ManagerId, fingerprint, "Extra panel agreed on site (historical)");
        ctx.Db.EquipmentSubstitutionItems.Add(new EquipmentSubstitutionItem
        {
            Id = Guid.NewGuid(), SubstitutionId = historical.Id, ProductId = panelProduct.Id, ProductType = "SOLAR_PANEL", Name = panelProduct.Name, ContractedQuantity = 12m, InstalledQuantity = 11,
        });
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        Assert.True((await installs.ReportCompletionAsync(leader, projectId, "All panels installed.", null, None)).Succeeded);
        var accepted = await InternalAcceptance.AcceptAsync(ctx, projectId, paid.ManagerId);
        Assert.True(accepted.Succeeded, accepted.Message);

        // Flow 3: an after-sales repair that replaced an asset (replacement lineage + source request on installed_asset).
        var handedOver = await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId);
        var repair = new SmartSolar.Modules.AfterSales.ServiceRequest
        {
            Id = Guid.NewGuid(), RequestNumber = "AS-PG-0001", Kind = SmartSolar.Modules.AfterSales.ServiceRequestKinds.Fault,
            Status = SmartSolar.Modules.AfterSales.ServiceRequestStatuses.Submitted, CustomerUserId = paid.CustomerId, ProjectId = projectId,
            PropertySiteId = handedOver.PropertySiteId, Description = "Inverter fault", CreatedAt = ctx.Clock.GetUtcNow(), UpdatedAt = ctx.Clock.GetUtcNow(),
        };
        ctx.Db.ServiceRequests.Add(repair);
        var replaced = await ctx.Db.InstalledAssets.FirstAsync(a => a.ProjectId == projectId && a.AssetType == "INVERTER");
        ctx.Db.InstalledAssets.Add(new InstalledAsset
        {
            Id = Guid.NewGuid(), ProjectId = projectId, AssetType = replaced.AssetType, Manufacturer = replaced.Manufacturer, Model = replaced.Model,
            SerialNumber = replaced.SerialNumber + "-R", Status = InstalledAssetStatuses.PendingAcceptance, ReplacesAssetId = replaced.Id,
            ServiceRequestId = repair.Id, Specifications = "5 kW", RegisteredByUserId = leader, RegisteredAt = ctx.Clock.GetUtcNow(),
        });
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();

        var rag = new FakeRagServiceClient();
        var options = new SmartSolar.Modules.KnowledgeBase.RagOptions { Enabled = true, ServiceSharedSecret = new string('x', 32) };
        var uow = new SmartSolar.Infrastructure.Persistence.KnowledgeBase.KnowledgeUnitOfWork(ctx.Db);
        var admin = (await ctx.Scheduling.Inner.SeedUserAsync("KB admin")).Id;
        var file = await ctx.VerifiedFileAsync(admin, SmartSolar.Modules.Files.FilePurposes.KnowledgeDocument, "pdf");
        var documents = new SmartSolar.Modules.KnowledgeBase.KnowledgeDocumentHandlers(uow, ctx.Files(), options, ctx.Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SmartSolar.Modules.KnowledgeBase.KnowledgeDocumentHandlers>.Instance);
        var doc = (await documents.RegisterAsync(admin, file, "Warranty", "WARRANTY", null, None)).Value!;
        await new SmartSolar.Modules.KnowledgeBase.KnowledgeIngestionService(uow, new SmartSolar.Infrastructure.Persistence.FileStore(ctx.Db), rag, options, ctx.Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SmartSolar.Modules.KnowledgeBase.KnowledgeIngestionService>.Instance).RunDueAsync(10, None);
        var ready = (await documents.GetAsync(doc.DocumentId, None)).Value!;
        // Published for all signed-in roles (shared scope): the customer may retrieve it.
        Assert.NotNull((await documents.PublishAsync(admin, doc.DocumentId, ready.Versions![0].VersionId, ready.Revision, true, null, None)).Value);
        var chat = new SmartSolar.Modules.KnowledgeBase.ChatService(uow, rag, options, ctx.Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SmartSolar.Modules.KnowledgeBase.ChatService>.Instance);
        var answer = await chat.AskAsync(paid.CustomerId, null, "Bảo hành bao lâu?", "q-1", None);
        Assert.True(answer.Succeeded && answer.Value!.Grounded, answer.Message);
        // An in-flight question (reservation not yet completed).
        var now = ctx.Clock.GetUtcNow();
        Assert.True((await uow.TryReserveUsageAsync(paid.CustomerId, DateOnly.FromDateTime(now.UtcDateTime), 100, options, now, now.AddMinutes(3), None)).Reserved);

        await PopulateRevisionBranchesAsync(ctx);
        await PopulateTerminalBranchAsync(ctx);
    }

    /// <summary>A third request: its quotation declined on site, a revision draft, then the request withdrawn (M-1 rows and foreign keys).</summary>
    private static async Task PopulateTerminalBranchAsync(InstallationWorkflowTestContext ctx)
    {
        ctx.Clock.Now = DefaultNow.ToUniversalTime();
        var (survey, issued) = await QuotationTests.IssuedAsync(ctx, "Third customer");
        var quotations = ctx.Quotations();
        Assert.True((await OnSiteDecision.DeclineAsync(ctx, survey.Technician.Id, issued.QuotationId, "Too expensive")).Succeeded);
        Assert.True((await quotations.CreateRevisionAsync(survey.Sales.Id, issued.QuotationId, None)).Succeeded);
        var withdrawn = await quotations.WithdrawRequestAsync(survey.Request.Customer.Id, survey.Request.Request.Id, "Moving", None);
        Assert.True(withdrawn.Succeeded, withdrawn.Message);

        // M-7: a fourth request whose initial DRAFT contract is discarded, then the request is closed.
        ctx.Clock.Now = DefaultNow.ToUniversalTime();
        var ready = await ContractTests.AcceptedQuotationAsync(ctx, "Fourth customer");
        var draft = await ContractTests.DraftAsync(ctx, ready, "Terms");
        Assert.True((await ctx.Contracts().DiscardAsync(ready.Survey.Sales.Id, draft.ContractId, draft.Revision, "Customer withdrew", None)).Succeeded);
        Assert.True((await quotations.CloseRequestAsync(ready.Survey.Sales.Id, ready.Survey.Request.Request.Id, "CUSTOMER_DECLINED", null, None)).Succeeded);
        // A legacy contract that still carries its Sales owner (rows written before the 2026-11-17 simplified flow).
        Assert.Equal(1, await ctx.Db.CustomerContracts.Where(c => c.Id == draft.ContractId)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.SalesUserId, ready.Survey.Sales.Id)));

        // Simplified flow: a fifth customer pays a SIGNED contract in cash, confirmed by the Manager with receipt evidence.
        ctx.Clock.Now = DefaultNow.ToUniversalTime();
        var signed = await SimplifiedFlowFixture.SignedAsync(ctx, "Fifth customer");
        var payments = ctx.PaymentsWithCash();
        Assert.True((await payments.SelectCashAsync(signed.Cart.CustomerId, signed.Contract.ContractId, None)).Succeeded);
        var evidence = await ctx.VerifiedFileAsync(signed.Manager.Id, SmartSolar.Modules.Files.FilePurposes.PaymentEvidence);
        var cash = await payments.ConfirmCashAsync(signed.Manager.Id, signed.Contract.ContractId,
            new(signed.Contract.TotalAmount, "PT-PG-0001", evidence, "Receipt booklet 12"), None);
        Assert.True(cash.Succeeded, cash.Message);
    }

    /// <summary>A second request: on-site amendment with a file, quotation document and revision, contract amendment.</summary>
    private static async Task PopulateRevisionBranchesAsync(InstallationWorkflowTestContext ctx)
    {
        ctx.Clock.Now = DefaultNow.ToUniversalTime();
        var (survey, issued) = await QuotationTests.IssuedAsync(ctx, "Second customer");

        var report = await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == survey.Request.Request.Id);
        // A survey reused from this report without an appointment (2026-12-21 replacement purchase shape): onsite_survey_report.reused_from_report_id.
        var reusedRequest = new SmartSolar.Modules.PreSurvey.Entities.SurveyRequest
        {
            Id = Guid.NewGuid(), PropertySiteId = survey.Request.Request.PropertySiteId, Source = SmartSolar.Modules.PreSurvey.Entities.SurveyRequestSources.DirectBooking,
            Status = SmartSolar.Modules.PreSurvey.Enums.SurveyRequestStatus.Completed, SubmittedAt = ctx.Clock.GetUtcNow(),
        };
        ctx.Db.SurveyRequests.Add(reusedRequest);
        await ctx.Db.SaveChangesAsync();
        ctx.Db.OnSiteSurveyReports.Add(new SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyReport
        {
            Id = Guid.NewGuid(), SurveyRequestId = reusedRequest.Id, AppointmentId = null, TechnicianUserId = report.TechnicianUserId,
            Status = SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyStatuses.Completed, Version = 1, StartedAt = ctx.Clock.GetUtcNow(), CompletedAt = ctx.Clock.GetUtcNow(),
            ReusedFromReportId = report.Id, ReusedFromVersion = report.Version, CreatedAt = ctx.Clock.GetUtcNow(), UpdatedAt = ctx.Clock.GetUtcNow(),
        });
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var photo = await ctx.VerifiedFileAsync(survey.Technician.Id, SmartSolar.Modules.Files.FilePurposes.OnSiteSurveyEvidence);
        var amended = await ctx.OnSite().AmendAsync(new SmartSolar.Modules.OnSiteSurveys.AmendOnSiteSurveyCommand(survey.Technician.Id, survey.AppointmentId,
            "Re-measured the east roof", OnSiteSurveyTests.FullData(), [photo], report.Revision), None);
        Assert.True(amended.Succeeded, amended.Message);

        var quotations = ctx.Quotations();
        var pdf = await ctx.VerifiedFileAsync(survey.Sales.Id, SmartSolar.Modules.Files.FilePurposes.QuotationDocument, "pdf");
        Assert.True((await quotations.AttachDocumentAsync(survey.Sales.Id, issued.QuotationId, pdf, None)).Succeeded);
        // The amendment made the issued v1 outdated: Sales revises it, confirms the lines against survey v2, issues; v2 was accepted in the app (legacy data).
        var revision = await quotations.CreateRevisionAsync(survey.Sales.Id, issued.QuotationId, None);
        Assert.True(revision.Succeeded, revision.Message);
        var confirmed = await quotations.ConfirmSurveyVersionAsync(survey.Sales.Id, revision.Value!.QuotationId, revision.Value.Revision, "Re-measured roof checked", None);
        Assert.True(confirmed.Succeeded, confirmed.Message);
        var v2 = await quotations.IssueAsync(survey.Sales.Id, confirmed.Value!.QuotationId, confirmed.Value.Revision, None);
        Assert.True(v2.Succeeded, v2.Message);
        await ctx.EnsureInstallationWarrantyOptionAsync();
        var draftId = await LegacyFlowData.CustomerAcceptedWithDraftAsync(ctx.Db, v2.Value!.QuotationId, ctx.Clock.GetUtcNow());

        var contracts = ctx.Contracts();
        var draft = (await contracts.UpdateTermsAsync(survey.Sales.Id, draftId, (await contracts.GetForStaffAsync(survey.Sales.Id, true, draftId, None)).Value!.Revision,
            "Terms", None)).Value!;
        var contract = (await contracts.IssueAsync(survey.Sales.Id, draft.ContractId, draft.Revision, None)).Value!;
        var amendment = await contracts.CreateAmendmentAsync(survey.Sales.Id, contract.ContractId, "Amended terms", None);
        Assert.True(amendment.Succeeded, amendment.Message);

    }
}
