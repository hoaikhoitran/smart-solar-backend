using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SmartSolar.Infrastructure.Persistence;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Payments;
using SmartSolar.Modules.Scheduling.Dispatch;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;
using SmartSolar.Tests.Unit.InstallationWorkflow;

namespace SmartSolar.Tests.Integration.Persistence;

/// <summary>
/// Migration <c>DatabaseIntegrityHardening</c> on a real PostgreSQL through the real EF migration chain: the 16 parent keys and 26 cross-entity
/// foreign keys exist and are validated with the designed shape; every supported workflow still writes its data (built by the production handlers
/// with the constraints active); each constraint rejects an inconsistent relationship; deferred constraints are checked at commit; optional
/// references stay optional (MATCH SIMPLE); Up/Down/Up restores the exact previous catalog and leaves RLS, policies and grants unchanged; and an
/// interrupted run (invalid leftover index, conflicting object, constraint left NOT VALID) is handled on retry; Down drops only the objects the
/// migration created (ownership marker), keeps pre-existing identical objects, refuses before dropping anything on a conflict, and completes after an
/// interruption. Data is SYNTHETIC.
/// </summary>
public sealed class PostgresIntegrityHardeningTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static (string Hardening, string Previous) Migrations(AppDbContext db)
    {
        var all = db.GetService<IMigrationsAssembly>().Migrations.Keys.Order(StringComparer.Ordinal).ToList();
        var index = all.FindIndex(m => m.EndsWith("_DatabaseIntegrityHardening", StringComparison.Ordinal));
        Assert.True(index > 0, "The DatabaseIntegrityHardening migration was not found.");
        return (all[index], all[index - 1]);
    }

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

    private static string NameArray(IEnumerable<string> names) => $"ARRAY[{string.Join(", ", names.Select(n => $"'{n}'"))}]::text[]";

    private static async Task ExecAsync(PostgresTestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Every constraint and index definition plus RLS flags, policies and grants: the catalog fingerprint compared across Up/Down.</summary>
    private const string CatalogSql = """
        SELECT 'constraint', conrelid::regclass::text, conname, pg_get_constraintdef(oid) FROM pg_constraint WHERE connamespace = 'public'::regnamespace
        UNION ALL SELECT 'index', tablename, indexname, indexdef FROM pg_indexes WHERE schemaname = 'public'
        UNION ALL SELECT 'trigger', tgrelid::regclass::text, tgname, pg_get_triggerdef(oid) FROM pg_trigger WHERE NOT tgisinternal AND tgrelid::regclass::text NOT LIKE 'pg\_%'
        UNION ALL SELECT 'comment', k.conrelid::regclass::text, k.conname, d.description FROM pg_description d JOIN pg_constraint k ON k.oid = d.objoid
            WHERE d.classoid = 'pg_constraint'::regclass AND k.connamespace = 'public'::regnamespace
        UNION ALL SELECT 'comment', 'relation', c.relname, d.description FROM pg_description d JOIN pg_class c ON c.oid = d.objoid
            WHERE d.classoid = 'pg_class'::regclass AND d.objsubid = 0 AND c.relnamespace = 'public'::regnamespace
        ORDER BY 1, 2, 3, 4
        """;

    private const string SecuritySql = """
        SELECT 'rls', c.relname, c.relrowsecurity::text, c.relforcerowsecurity::text FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r'
        UNION ALL SELECT 'policy', polrelid::regclass::text, polname, pg_get_expr(polqual, polrelid) FROM pg_policy
        UNION ALL SELECT 'grant', grantee || ':' || table_name, privilege_type, is_grantable FROM information_schema.role_table_grants WHERE table_schema = 'public'
        ORDER BY 1, 2, 3, 4
        """;

    // ================================================================== catalog

    [PostgresFact]
    public async Task Every_key_and_constraint_exists_validated_with_the_designed_shape()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
        // Objects on the tables dropped by FinalSchemaCleanup (2026-12-13) went with their tables.
        static bool Kept(string table) => !SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog.DroppedTables.Contains(table);
        foreach (var key in IntegrityHardeningCatalog.Keys.Where(k => Kept(k.Table)))
        {
            var row = Assert.Single(await RowsAsync(database, $"""
                SELECT t.relname, i.indisunique, i.indisvalid, i.indimmediate, i.indpred IS NULL AND i.indexprs IS NULL,
                       array_to_string(ARRAY(SELECT a.attname FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(n, o) JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.n ORDER BY k.o), ',')
                FROM pg_class c JOIN pg_index i ON i.indexrelid = c.oid JOIN pg_class t ON t.oid = i.indrelid
                WHERE c.relname = '{key.Name}' AND c.relnamespace = 'public'::regnamespace
                """));
            Assert.Equal($"{key.Table} | True | True | True | True | {string.Join(",", key.Columns)}", row);
        }
        foreach (var fk in IntegrityHardeningCatalog.ForeignKeys.Where(f => Kept(f.Table)))
        {
            var row = Assert.Single(await RowsAsync(database, $"""
                SELECT k.contype, k.convalidated, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.confrelid::regclass::text,
                       array_to_string(ARRAY(SELECT a.attname FROM unnest(k.conkey) WITH ORDINALITY x(n, o) JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.n ORDER BY x.o), ','),
                       array_to_string(ARRAY(SELECT a.attname FROM unnest(k.confkey) WITH ORDINALITY x(n, o) JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.n ORDER BY x.o), ',')
                FROM pg_constraint k WHERE k.conname = '{fk.Name}' AND k.conrelid = 'public.{fk.Table}'::regclass
                """));
            Assert.Equal($"f | True | {fk.Deferred} | {fk.Deferred} | s | a | a | {fk.Principal} | {string.Join(",", fk.Columns)} | {string.Join(",", fk.PrincipalColumns)}", row);
        }
        Assert.Equal(16, IntegrityHardeningCatalog.Keys.Count);
        Assert.Equal(26, IntegrityHardeningCatalog.ForeignKeys.Count);
        Assert.DoesNotContain(IntegrityHardeningCatalog.ForeignKeys, f => f.Table == "iot_device_binding");   // H17 excluded: historical IoT ownership
        // Existing single-column FKs are all kept by this migration: 358 FKs right after it (database migrated forward to it only).
        await using (var atHardening = await PostgresTestDatabase.CreateAsync(upToMigration: Migrations(database.NewContext()).Hardening))
            Assert.Equal(["358"], await RowsAsync(atHardening, "SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f'"));
        // At head: 358 - 28 (LegacySchemaCleanup removed the retired tables and columns with their FKs) - 41 (RedundantForeignKeyReduction)
        // + 15 (AssetSerialAndOffSiteRepair: equipment_pickup_receipt 2, equipment_pickup_item 13) = 304.
        // + 25 (BusinessV3StructuredWarranty: 10 added keys + 15 in new tables) + 0 (ContractSignBeforeDepositAndDirectCash) = 329
        // + 6 (SimplifiedInstallationStartAndNoRefund: safety checker and assignment of the project, survey conditions confirmer, unapplied_payment 3) = 335
        // + 4 (WarrantyReplacementPolicy / ReplacementPurchaseContracts) = 339 - 36 (FinalSchemaCleanup: the 9 dropped tables, the retired confirmer
        // columns and the two entitlement links) = 303 - 1 (FinalBusinessAndSchemaConsolidation: fk_administrative_legacy_commune_map_commune) = 302
        // + 2 (OnSiteReplacementPurchaseOrigin: survey_request origin device and origin item) = 304
        // + 2 (ReplacementSurveyReuse: the reused-from report, and the survey request of a report without an appointment) = 306.
        Assert.Equal(["306"], await RowsAsync(database, "SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f'"));
        // The four keys added after FinalSchemaCleanup, with their exact definitions (validated, immediate, RESTRICT).
        Assert.Equal([
                "onsite_survey_report | fk_onsite_survey_report_reused_from | FOREIGN KEY (reused_from_report_id) REFERENCES onsite_survey_report(id) ON DELETE RESTRICT | True | False",
                "onsite_survey_report | fk_onsite_survey_report_survey_request | FOREIGN KEY (survey_request_id) REFERENCES survey_request(id) ON DELETE RESTRICT | True | False",
                "survey_request | fk_survey_request_origin_asset | FOREIGN KEY (origin_asset_id) REFERENCES installed_asset(id) ON DELETE RESTRICT | True | False",
                "survey_request | fk_survey_request_origin_service_item | FOREIGN KEY (origin_service_item_id) REFERENCES service_item(id) ON DELETE RESTRICT | True | False",
            ],
            await RowsAsync(database, """
                SELECT k.conrelid::regclass::text, k.conname, pg_get_constraintdef(k.oid), k.convalidated, k.condeferrable FROM pg_constraint k
                WHERE k.contype = 'f' AND k.conname IN ('fk_onsite_survey_report_reused_from', 'fk_onsite_survey_report_survey_request',
                                                       'fk_survey_request_origin_asset', 'fk_survey_request_origin_service_item')
                ORDER BY 1, 2
                """));
        Assert.Equal(["0"], await RowsAsync(database, "SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND NOT convalidated"));
        // Ownership evidence: every object the migration created carries the marker; no build index is left behind (4 FKs left with their tables).
        Assert.Equal(["22 | 16 | 0"], await RowsAsync(database, OwnershipSql));
    }

    /// <summary>Marked constraints | marked keys | leftover build indexes.</summary>
    private static string OwnershipSql => $"""
        SELECT (SELECT count(*) FROM pg_constraint k WHERE k.conname = ANY ({NameArray(IntegrityHardeningCatalog.ForeignKeys.Select(f => f.Name))})
                  AND obj_description(k.oid, 'pg_constraint') = '{IntegrityHardeningCatalog.OwnershipMarker}'),
               (SELECT count(*) FROM pg_class c WHERE c.relname = ANY ({NameArray(IntegrityHardeningCatalog.Keys.Select(k => k.Name))})
                  AND c.relnamespace = 'public'::regnamespace AND obj_description(c.oid, 'pg_class') = '{IntegrityHardeningCatalog.OwnershipMarker}'),
               (SELECT count(*) FROM pg_class c WHERE c.relname = ANY ({NameArray(IntegrityHardeningCatalog.Keys.Select(k => k.BuildName))}))
        """;

    /// <summary>Present hardening constraints | present hardening keys (whoever created them).</summary>
    private static string PresenceSql => $"""
        SELECT (SELECT count(*) FROM pg_constraint WHERE conname = ANY ({NameArray(IntegrityHardeningCatalog.ForeignKeys.Select(f => f.Name))})),
               (SELECT count(*) FROM pg_class WHERE relname = ANY ({NameArray(IntegrityHardeningCatalog.Keys.Select(k => k.Name))}) AND relnamespace = 'public'::regnamespace)
        """;

    // ================================================================== legitimate workflows + rejection of every inconsistent relationship

    private sealed record World(PostgresTestDatabase Database, AfterSalesTestContext After, AfterSalesTechnicianCashTests.Quoted Q, Guid AfterSalesAttempt, Guid SuspectedRequest,
        PaymentPlanFlow.Agreed Bundle, Guid BundleProject, Guid SubscriptionId, PaymentPlanFlow.Agreed Second, Guid SecondProject, Guid DepositAttempt) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await After.DisposeAsync();
    }

    /// <summary>
    /// Every supported shape of data written by the production handlers in one database, with the constraints active from the start: a legacy 100 %
    /// PayOS contract with handover, after-sales request and quotation paid in cash confirmed by the technician, a fault with a suspected
    /// asset and an IoT binding; a provisioned 30/70 bundle (cash installments, paper signature, schedule, project, acceptance, commitment ⇄ subscription);
    /// a second (deposit-first) 30/70 contract with a technician-confirmed cash deposit, a replaced signed page, an equipment substitution, a keyed asset
    /// registration, a pending PayOS balance (installment pointer) and an overdue collection case; and a dispatch request.
    /// </summary>
    private static async Task<World> WorldAsync(PostgresTestDatabase database)
    {
        var after = AfterSalesTestContext.CreateOn(database.NewContext());
        var q = await AfterSalesTechnicianCashTests.TechnicianQuotedAsync(after);
        var asAttempt = await AfterSalesTechnicianCashTests.CashOpenedAsync(after, q.H.TechnicianId, q.Quotation.QuotationId);
        await AfterSalesTechnicianCashTests.ConfirmedAsync(after, q.H.TechnicianId, q.Quotation.QuotationId, asAttempt, q.Quotation.CustomerAmount);
        var suspected = await after.FaultAsync(q.H, "Inverter shows error 2001", q.H.InverterId);
        var iot = IotTestContext.Over(after.Installation);
        var device = await iot.DeviceAsync(await iot.AdminAsync(), "ESP32-HARDENING");
        var bound = await iot.Bindings().BindAsync(q.H.ManagerId, q.H.ProjectId, device.Code, null, false, None);
        Assert.True(bound.Succeeded, bound.ErrorCode + " " + bound.Message);

        var bctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var (_, bundle, bundleProject, subscription) = await PerPanelServicePackageTests.ProvisionedAsync(bctx);

        var cctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var (w2, second) = await PerPanelServicePackageTests.AgreedBundleAsync(on: cctx);
        var ctx = cctx.Installation;
        // A deposit-first contract still in flight (paper pages after the deposit); its cash deposit is confirmed by the assigned technician (Business V4).
        await PaymentPlanFlow.LegacyDepositFirstAsync(ctx, second);
        var depositAttempt = await TechnicianCashConfirmationTests.CashChosenAsync(ctx, second, 1);
        var depAmount = (await PaymentPlanFlow.InstallmentAsync(ctx, second.ContractId, 1)).Amount;
        var depConfirmed = await TechnicianCashConfirmationTests.ConfirmAsync(ctx, second, 1, depositAttempt, depAmount, $"PT-{Guid.NewGuid():N}"[..20]);
        Assert.True(depConfirmed.Succeeded, depConfirmed.ErrorCode + " " + depConfirmed.Message);
        Assert.True((await ctx.Schedules().ProposeAsync(second.TechnicianId, false, second.ContractId, InstallationScheduleTests.Plan(note: "Agreed in person"), None)).Succeeded);
        var signatures = ctx.PaperSignatures();
        Assert.True((await signatures.StartAsync(SignatureActor.Technician, second.TechnicianId, second.ContractId, new StartSignatureSetInput(2, null, "signed"), None)).Succeeded);
        foreach (var page in new[] { 1, 1, 2 })   // page 1 uploaded twice: the first scan is replaced
            Assert.True((await signatures.PutPageAsync(SignatureActor.Technician, second.TechnicianId, second.ContractId, page,
                await ctx.VerifiedFileAsync(second.TechnicianId, FilePurposes.SignedContractPage), None)).Succeeded);
        Assert.True((await signatures.FinalizeAsync(SignatureActor.Technician, second.TechnicianId, second.ContractId, null, None)).Succeeded);
        var secondProject = (await ctx.Schedules().GetForCustomerAsync(second.CustomerId, second.ContractId, None)).Value!.First().ProjectId!.Value;
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, secondProject, second.Manager.Id);
        Assert.True((await ctx.Installations().StartProjectAsync(second.TechnicianId, secondProject, None)).Succeeded);
        await InstallationTests.AddCompletionEvidenceAsync(ctx, secondProject, second.TechnicianId);
        Assert.True((await ctx.Installations().RegisterAssetsAsync(second.TechnicianId, secondProject,
            PerPanelServicePackageTests.Serialised(w2.Cart.Catalog.Panel.Id, w2.Cart.Catalog.Inverter.Id, 10), None, "hardening-key-0001")).Succeeded);
        // The equipment-substitution table keeps its historical rows (approvals made before 2026-12-14, history only): one is seeded for the data shape.
        var fingerprint = (await ctx.Installations().GetForManagerAsync(secondProject, None)).Value!.Equipment!.Fingerprint;
        await HistoricalSubstitution.SeedAsync(ctx, secondProject, second.Manager.Id, fingerprint, "One panel short (historical)");
        Assert.True((await ctx.Installations().ReportCompletionAsync(second.TechnicianId, secondProject, "Done", null, None)).Succeeded);
        await PaymentPlanFlow.AcceptAsync(ctx, second, secondProject);
        var online = await ctx.InstallmentPayments().StartAsync(InstallmentPayer.Customer, second.CustomerId, second.ContractId, 2, "ONLINE", None);
        Assert.True(online.Succeeded, online.ErrorCode + " " + online.Message);
        var balance = await PaymentPlanFlow.InstallmentAsync(ctx, second.ContractId, 2);
        ctx.Clock.Now = balance.DueAt!.Value.AddMinutes(1);
        Assert.True(await ctx.Ledger().SweepOverdueAsync(50, None) >= 1);

        var sched = after.Installation.Scheduling;
        sched.Clock.Now = SchedulingTestContext.DefaultNow.ToUniversalTime();
        var uncovered = await sched.SeedSurveyRequestAsync(null, "Uncovered hardening customer", communeCode: SchedulingTestContext.BenThanh);
        Assert.True((await sched.Dispatch().CreateAsync(new CreateDispatchRequestCommand(uncovered.Customer.Id, uncovered.Request.Id, [], "Please call first"), None)).Succeeded);

        // Every data shape is present (pending and paid installments, an overdue notice, a replaced page, …). The cash receipt and collection case tables were
        // dropped on 2026-12-13.
        Assert.Equal(["1"], await RowsAsync(database, "SELECT count(*) FROM contract_installment WHERE status <> 'PAID' AND current_payment_attempt_id IS NOT NULL"));
        Assert.Equal(["1 | 1 | 1 | 1 | 1"], await RowsAsync(database,
            "SELECT (SELECT count(*) FROM contract_signed_page WHERE replaced_at IS NOT NULL), (SELECT count(*) FROM contract_installment WHERE overdue_notified_at IS NOT NULL), (SELECT count(*) FROM installation_equipment_substitution), (SELECT count(*) FROM iot_device_binding), (SELECT count(*) FROM dispatch_request)"));
        return new World(database, after, q, asAttempt, suspected.RequestId, bundle, bundleProject, subscription.Id, second, secondProject, depositAttempt);
    }

    [PostgresFact]
    public async Task Every_supported_workflow_writes_its_data_and_every_constraint_rejects_an_inconsistent_relationship()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
        await using var w = await WorldAsync(database);
        string legacyProject = $"{w.Q.H.ProjectId}", legacyContract = $"{w.Q.H.ContractId}", legacyCustomer = $"{w.Q.H.CustomerId}", bundleProject = $"{w.BundleProject}",
            bundleContract = $"{w.Bundle.ContractId}", bundleCustomer = $"{w.Bundle.CustomerId}", secondContract = $"{w.Second.ContractId}", secondProject = $"{w.SecondProject}";
        var probes = new (string Id, string Sql)[]
        {
            ("H1", $"UPDATE installation_project SET customer_user_id = '{legacyCustomer}' WHERE id = '{secondProject}'"),
            ("H2", $"UPDATE installation_project SET property_site_id = (SELECT property_site_id FROM installation_project WHERE id = '{bundleProject}') WHERE id = '{secondProject}'"),
            ("H3", $"UPDATE quotation SET customer_user_id = '{legacyCustomer}' WHERE id = (SELECT quotation_id FROM customer_contract WHERE id = '{secondContract}')"),
            ("H4", $"UPDATE service_request SET customer_user_id = '{bundleCustomer}' WHERE project_id = '{legacyProject}'"),
            ("H5", $"UPDATE service_request SET suspected_asset_id = (SELECT id FROM installed_asset WHERE project_id = '{bundleProject}' LIMIT 1) WHERE id = '{w.SuspectedRequest}'"),
            ("H6", $"UPDATE contract_signed_page SET contract_id = '{legacyContract}' WHERE contract_id = '{secondContract}'"),
            ("H9", $"UPDATE service_subscription SET customer_user_id = '{legacyCustomer}' WHERE id = '{w.SubscriptionId}'"),
            ("H10", $"UPDATE service_subscription SET project_id = '{legacyProject}' WHERE id = '{w.SubscriptionId}'"),
            ("H13", $"UPDATE installation_schedule_proposal SET customer_user_id = '{legacyCustomer}' WHERE contract_id = '{bundleContract}'"),
            ("H14", $"UPDATE installation_schedule_proposal SET property_site_id = (SELECT property_site_id FROM installation_project WHERE id = '{legacyProject}') WHERE contract_id = '{bundleContract}'"),
            ("H15", $"UPDATE installation_schedule_proposal SET project_id = '{secondProject}' WHERE contract_id = '{bundleContract}'"),
            ("H16", $"UPDATE installation_equipment_substitution SET contract_id = '{bundleContract}' WHERE project_id = '{secondProject}'"),
            ("H18", $"UPDATE installed_asset SET service_request_id = '{w.SuspectedRequest}' WHERE id = (SELECT id FROM installed_asset WHERE project_id = '{bundleProject}' LIMIT 1)"),
            ("H19", $"UPDATE payment_attempt SET customer_user_id = '{bundleCustomer}' WHERE contract_id = '{legacyContract}'"),
            ("H20", $"UPDATE contract_installment SET current_payment_attempt_id = '{w.DepositAttempt}' WHERE contract_id = '{secondContract}' AND sequence = 2"),
            ("H20", $"UPDATE contract_installment SET current_payment_attempt_id = '{w.AfterSalesAttempt}' WHERE contract_id = '{secondContract}' AND sequence = 2"),
            ("H20", $"UPDATE contract_installment SET current_payment_attempt_id = gen_random_uuid() WHERE contract_id = '{secondContract}' AND sequence = 2"),
            ("H21", $"UPDATE service_subscription SET contract_service_package_id = NULL WHERE id = '{w.SubscriptionId}'"),
            ("H21", $"UPDATE contract_service_package SET subscription_id = gen_random_uuid() WHERE contract_id = '{bundleContract}'"),
            ("H21", $"UPDATE service_subscription SET contract_service_package_id = (SELECT id FROM contract_service_package WHERE contract_id = '{secondContract}') WHERE id = '{w.SubscriptionId}'"),
            ("H22", $"UPDATE dispatch_request SET property_site_id = (SELECT property_site_id FROM installation_project WHERE id = '{legacyProject}')"),
            ("H23", $"UPDATE technician_appointment SET property_site_id = (SELECT property_site_id FROM installation_project WHERE id = '{bundleProject}') WHERE survey_request_id = (SELECT survey_request_id FROM installation_project WHERE id = '{legacyProject}')"),
            ("H24", $"UPDATE quotation SET onsite_survey_report_id = (SELECT r.id FROM onsite_survey_report r JOIN installation_project p ON p.survey_request_id = r.survey_request_id WHERE p.id = '{bundleProject}' LIMIT 1) WHERE id = (SELECT quotation_id FROM customer_contract WHERE id = '{legacyContract}')"),
            ("H25", $"UPDATE onsite_survey_report SET appointment_id = (SELECT r.appointment_id FROM onsite_survey_report r JOIN installation_project p ON p.survey_request_id = r.survey_request_id WHERE p.id = '{bundleProject}' LIMIT 1) WHERE survey_request_id = (SELECT survey_request_id FROM installation_project WHERE id = '{legacyProject}')"),
            ("H26", $"UPDATE installed_asset SET replaces_asset_id = (SELECT id FROM installed_asset WHERE project_id = '{bundleProject}' LIMIT 1) WHERE id = '{w.Q.H.InverterId}'"),
        };
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var immediate = new NpgsqlCommand("SET CONSTRAINTS ALL IMMEDIATE", connection, transaction)) await immediate.ExecuteNonQueryAsync();
        var outcomes = new List<string>();
        foreach (var (id, sql) in probes)
        {
            await using (var savepoint = new NpgsqlCommand("SAVEPOINT probe", connection, transaction)) await savepoint.ExecuteNonQueryAsync();
            try
            {
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                outcomes.Add($"{id}: ACCEPTED {await command.ExecuteNonQueryAsync()} rows");
            }
            catch (PostgresException ex)
            {
                // H21a and H21b protect one pair: whichever side is checked first rejects it.
                var expected = id == "H21" ? IntegrityHardeningCatalog.ForeignKeys.Where(f => f.Id.StartsWith("H21")).Select(f => f.Name).ToList()
                    : IntegrityHardeningCatalog.ForeignKeys.Where(f => f.Id == id).Select(f => f.Name).ToList();
                outcomes.Add(ex.SqlState == PostgresErrorCodes.ForeignKeyViolation && expected.Contains(ex.ConstraintName!) ? $"{id}: rejected" : $"{id}: {ex.SqlState} {ex.ConstraintName}");
            }
            await using (var rollback = new NpgsqlCommand("ROLLBACK TO SAVEPOINT probe", connection, transaction)) await rollback.ExecuteNonQueryAsync();
        }
        Assert.Equal(probes.Select(p => $"{p.Id}: rejected"), outcomes);

        // H17 is excluded on purpose: the IoT binding keeps the owner at binding time as history.
        await using (var iot = new NpgsqlCommand($"UPDATE iot_device_binding SET customer_user_id = '{bundleCustomer}' WHERE project_id = '{legacyProject}'", connection, transaction))
            Assert.Equal(1, await iot.ExecuteNonQueryAsync());
        await transaction.RollbackAsync();
    }

    [PostgresFact]
    public async Task Deferred_constraints_are_checked_at_commit_optional_references_stay_optional_and_payment_items_keep_their_rules()
    {
        await using var database = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
        await using var w = await WorldAsync(database);
        var secondContract = $"{w.Second.ContractId}";
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        // commit: COMMIT (deferred constraints checked there). Otherwise every deferred constraint is forced with SET CONSTRAINTS ALL IMMEDIATE,
        // then the transaction is rolled back: the check runs without keeping the change.
        async Task<string?> TransactionAsync(bool commit, params string[] statements)
        {
            await using var transaction = await connection.BeginTransactionAsync();
            try
            {
                foreach (var sql in commit ? statements : statements.Append("SET CONSTRAINTS ALL IMMEDIATE"))
                {
                    await using var command = new NpgsqlCommand(sql, connection, transaction);
                    await command.ExecuteNonQueryAsync();
                }
                if (commit) await transaction.CommitAsync();
                else await transaction.RollbackAsync();
                return null;
            }
            catch (PostgresException ex)
            {
                try { await transaction.RollbackAsync(); } catch (InvalidOperationException) { /* already completed by the failed COMMIT */ }
                return $"{ex.SqlState} {ex.ConstraintName}";
            }
        }
        var pointer = $"(SELECT current_payment_attempt_id FROM contract_installment WHERE contract_id = '{secondContract}' AND sequence = 2)";
        var original = Assert.Single(await RowsAsync(database, $"SELECT {pointer}"));

        // H20 (deferred): an inconsistent pointer is tolerated inside the transaction and refused at COMMIT …
        Assert.Equal($"{PostgresErrorCodes.ForeignKeyViolation} fk_contract_installment_current_attempt_item",
            await TransactionAsync(true, $"UPDATE contract_installment SET current_payment_attempt_id = gen_random_uuid() WHERE contract_id = '{secondContract}' AND sequence = 2"));
        // … and accepted when the transaction restores consistency before COMMIT (the ordering EF uses with the new attempt and its item).
        Assert.Null(await TransactionAsync(true,
            $"UPDATE contract_installment SET current_payment_attempt_id = gen_random_uuid() WHERE contract_id = '{secondContract}' AND sequence = 2",
            $"UPDATE contract_installment SET current_payment_attempt_id = '{original}' WHERE contract_id = '{secondContract}' AND sequence = 2"));
        Assert.Equal([original], await RowsAsync(database, $"SELECT {pointer}"));

        // H21a/b (deferred): unlinking one side alone fails at COMMIT; unlinking both sides in one transaction is consistent.
        Assert.Equal($"{PostgresErrorCodes.ForeignKeyViolation} fk_contract_service_package_subscription_pair",
            await TransactionAsync(true, $"UPDATE service_subscription SET contract_service_package_id = NULL WHERE id = '{w.SubscriptionId}'"));
        Assert.Null(await TransactionAsync(false,
            $"UPDATE service_subscription SET contract_service_package_id = NULL WHERE id = '{w.SubscriptionId}'",
            $"UPDATE contract_service_package SET subscription_id = NULL, status = 'RECONCILIATION_REQUIRED' WHERE contract_id = '{w.Bundle.ContractId}'"));

        // Optional references stay optional (MATCH SIMPLE): NULL is accepted wherever the column is nullable (an unconfirmed schedule proposal's NULL
        // project_id and an unactivated subscription's NULL project_id are written by the scheduling and package flows of the PostgreSQL suite; confirmed
        // proposals and active subscriptions must keep them: ck_installation_schedule_proposal_confirmed, ck_service_subscription_active).
        foreach (var sql in new[]
                 {
                     $"UPDATE service_request SET suspected_asset_id = NULL WHERE id = '{w.SuspectedRequest}'",
                     $"UPDATE contract_installment SET current_payment_attempt_id = NULL WHERE contract_id = '{secondContract}' AND sequence = 2",
                 })
            Assert.Null(await TransactionAsync(false, sql));

        // Payment items: one item per installment and attempt (new unique key) …
        Assert.Equal($"{PostgresErrorCodes.UniqueViolation} ak_payment_attempt_item_attempt_installment", await TransactionAsync(false, $"""
            INSERT INTO payment_attempt_item (id, payment_attempt_id, item_type, contract_id, subscription_id, quotation_id, amount, status, note, installation_quotation_id, contract_installment_id)
            SELECT gen_random_uuid(), payment_attempt_id, item_type, contract_id, subscription_id, quotation_id, amount, 'PENDING', note, installation_quotation_id, contract_installment_id
            FROM payment_attempt_item WHERE payment_attempt_id = '{w.DepositAttempt}'
            """));
        // … while items without an installment (after-sales, packages) may share an attempt as before (NULLs are distinct).
        Assert.Null(await TransactionAsync(false, $"""
            INSERT INTO payment_attempt_item (id, payment_attempt_id, item_type, subscription_id, amount, status)
            VALUES (gen_random_uuid(), '{w.AfterSalesAttempt}', 'DISASTER_PACKAGE', '{w.SubscriptionId}', 1000, 'PENDING')
            """));
    }

    // ================================================================== Up / Down / Up and security objects

    [PostgresFact]
    public async Task Up_Down_Up_restores_the_exact_previous_catalog_and_leaves_rls_policies_and_grants_unchanged()
    {
        await using var probe = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
        var (hardening, previous) = Migrations(probe.NewContext());
        await using var database = await PostgresTestDatabase.CreateAsync(upToMigration: previous);
        var role = $"hardening_reader_{Guid.NewGuid():N}"[..30];
        await ExecAsync(database, $"CREATE ROLE {role} NOLOGIN; GRANT SELECT ON public.customer_contract, public.installation_project TO {role}");
        try
        {
            var catalogBefore = await RowsAsync(database, CatalogSql);
            var securityBefore = await RowsAsync(database, SecuritySql);

            await using (var up = database.NewContext()) await up.GetService<IMigrator>().MigrateAsync(hardening);   // forward to the migration under test only (LegacySchemaCleanup after it is irreversible)
            Assert.Equal(hardening, (await database.NewContext().Database.GetAppliedMigrationsAsync()).Last());
            Assert.Equal(securityBefore, await RowsAsync(database, SecuritySql));
            Assert.Equal(["26 | 16 | 0"], await RowsAsync(database, OwnershipSql));
            Assert.Equal(["26 | 16"], await RowsAsync(database, $"""
                SELECT (SELECT count(*) FROM pg_constraint WHERE conname = ANY ({NameArray(IntegrityHardeningCatalog.ForeignKeys.Select(f => f.Name))}) AND convalidated),
                       (SELECT count(*) FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE c.relname = ANY ({NameArray(IntegrityHardeningCatalog.Keys.Select(k => k.Name))}) AND i.indisvalid)
                """));

            await using (var down = database.NewContext()) await down.GetService<IMigrator>().MigrateAsync(previous);
            Assert.Equal(catalogBefore, await RowsAsync(database, CatalogSql));   // only the migration's objects were removed
            Assert.Equal(["0 | 0"], await RowsAsync(database, PresenceSql));
            Assert.Equal(securityBefore, await RowsAsync(database, SecuritySql));
            Assert.Equal(previous, (await database.NewContext().Database.GetAppliedMigrationsAsync()).Last());

            await using (var again = database.NewContext()) await again.GetService<IMigrator>().MigrateAsync(hardening);   // Up again; LegacySchemaCleanup (drops legacy tables and their grants) is not part of this round trip
            Assert.Equal(hardening, (await database.NewContext().Database.GetAppliedMigrationsAsync()).Last());
            Assert.Equal(securityBefore, await RowsAsync(database, SecuritySql));
        }
        finally
        {
            await ExecAsync(database, $"REVOKE ALL ON public.customer_contract, public.installation_project FROM {role}; DROP ROLE {role}");
        }
    }

    // ================================================================== interrupted runs and safe retry

    private static string Mark(string commentTarget) => $"COMMENT ON {commentTarget} IS '{IntegrityHardeningCatalog.OwnershipMarker}'";

    [PostgresFact]
    public async Task An_interrupted_key_build_is_dropped_and_rebuilt_and_an_invalid_index_not_created_by_the_migration_is_refused()
    {
        await using var probe = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
        var (hardening, previous) = Migrations(probe.NewContext());

        // An interrupted CREATE INDEX CONCURRENTLY of the migration leaves an INVALID index under the reserved build name (simulated as PostgreSQL leaves it).
        await using (var database = await PostgresTestDatabase.CreateAsync(upToMigration: previous))
        {
            await ExecAsync(database, "CREATE UNIQUE INDEX ak_customer_contract_id_customer__hbuild ON public.customer_contract (id, customer_user_id)");
            await ExecAsync(database, "UPDATE pg_index SET indisvalid = false WHERE indexrelid = 'public.ak_customer_contract_id_customer__hbuild'::regclass");

            await using (var up = database.NewContext()) await up.GetService<IMigrator>().MigrateAsync(hardening);   // forward to the migration under test only (LegacySchemaCleanup after it is irreversible)

            Assert.Equal(hardening, (await database.NewContext().Database.GetAppliedMigrationsAsync()).Last());
            Assert.Equal(["True"], await RowsAsync(database, "SELECT indisvalid FROM pg_index WHERE indexrelid = 'public.ak_customer_contract_id_customer'::regclass"));
            Assert.Equal(["26 | 16 | 0"], await RowsAsync(database, OwnershipSql));
        }

        // An INVALID index under the final name was not built by the migration (it never builds there): refused, never dropped automatically.
        await using (var database = await PostgresTestDatabase.CreateAsync(upToMigration: previous))
        {
            await ExecAsync(database, "CREATE UNIQUE INDEX ak_survey_request_id_property_site ON public.survey_request (id, property_site_id)");
            await ExecAsync(database, "UPDATE pg_index SET indisvalid = false WHERE indexrelid = 'public.ak_survey_request_id_property_site'::regclass");
            var refused = await Assert.ThrowsAnyAsync<Exception>(async () => { await using var up = database.NewContext(); await up.Database.MigrateAsync(); });
            Assert.Contains("ak_survey_request_id_property_site exists but is INVALID and was not created by this migration", refused.ToString());
            Assert.Contains(hardening, await database.NewContext().Database.GetPendingMigrationsAsync());
            Assert.Equal(["False"], await RowsAsync(database, "SELECT indisvalid FROM pg_index WHERE indexrelid = 'public.ak_survey_request_id_property_site'::regclass"));
        }
    }

    [PostgresFact]
    public async Task A_constraint_left_not_valid_by_an_interrupted_run_is_validated_on_retry()
    {
        await using var probe = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
        var (hardening, previous) = Migrations(probe.NewContext());
        await using var database = await PostgresTestDatabase.CreateAsync(upToMigration: previous);
        // A run of the migration that stopped after adding (NOT VALID, marked) but before validating this constraint and before recording the history row.
        await ExecAsync(database, "CREATE UNIQUE INDEX ak_contract_installment_id_contract ON public.contract_installment (id, contract_id)");
        await ExecAsync(database, Mark("INDEX public.ak_contract_installment_id_contract"));
        await ExecAsync(database, """
            ALTER TABLE public.contract_collection_case ADD CONSTRAINT fk_contract_collection_case_installment_contract
                FOREIGN KEY (installment_id, contract_id) REFERENCES public.contract_installment (id, contract_id) NOT VALID
            """);
        await ExecAsync(database, Mark("CONSTRAINT fk_contract_collection_case_installment_contract ON public.contract_collection_case"));
        Assert.Contains(hardening, await database.NewContext().Database.GetPendingMigrationsAsync());

        // Forward to the migration under test only: FinalSchemaCleanup (2026-12-12) later drops contract_collection_case with this constraint.
        await using (var up = database.NewContext()) await up.GetService<IMigrator>().MigrateAsync(hardening);

        Assert.Equal(["True"], await RowsAsync(database,
            "SELECT convalidated FROM pg_constraint WHERE conname = 'fk_contract_collection_case_installment_contract'"));
        Assert.Equal(["0"], await RowsAsync(database, "SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND NOT convalidated"));
        Assert.Equal(hardening, (await database.NewContext().Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(["26 | 16 | 0"], await RowsAsync(database, OwnershipSql));
    }

    [PostgresFact]
    public async Task A_conflicting_index_or_constraint_stops_the_migration_without_recording_it_and_the_retry_succeeds_once_resolved()
    {
        await using var probe = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
        var (hardening, previous) = Migrations(probe.NewContext());
        await using var database = await PostgresTestDatabase.CreateAsync(upToMigration: previous);

        // Same index name, different definition: refused, never silently accepted by IF NOT EXISTS.
        await ExecAsync(database, "CREATE UNIQUE INDEX ak_customer_contract_id_customer ON public.customer_contract (id, survey_request_id)");
        var indexConflict = await Assert.ThrowsAnyAsync<Exception>(async () => { await using var up = database.NewContext(); await up.Database.MigrateAsync(); });
        Assert.Contains("ak_customer_contract_id_customer already exists with a different definition", indexConflict.ToString());
        Assert.Contains(hardening, await database.NewContext().Database.GetPendingMigrationsAsync());
        await ExecAsync(database, "DROP INDEX public.ak_customer_contract_id_customer");

        // Same constraint name, different definition: refused as well.
        await ExecAsync(database, """
            ALTER TABLE public.service_subscription ADD CONSTRAINT fk_service_subscription_contract_owner
                FOREIGN KEY (contract_id) REFERENCES public.customer_contract (id) NOT VALID
            """);
        var constraintConflict = await Assert.ThrowsAnyAsync<Exception>(async () => { await using var up = database.NewContext(); await up.Database.MigrateAsync(); });
        Assert.Contains("fk_service_subscription_contract_owner already exists with a different definition", constraintConflict.ToString());
        Assert.Contains(hardening, await database.NewContext().Database.GetPendingMigrationsAsync());
        await ExecAsync(database, "ALTER TABLE public.service_subscription DROP CONSTRAINT fk_service_subscription_contract_owner");

        // Resolved: the retry completes and records the migration.
        await using (var retry = database.NewContext()) await retry.Database.MigrateAsync();
        Assert.Empty(await database.NewContext().Database.GetPendingMigrationsAsync());
        // At head: 22 of the 26 (FinalSchemaCleanup dropped contract_collection_case and cash_receipt_submission with their 4).
        Assert.Equal(["22"], await RowsAsync(database, $"SELECT count(*) FROM pg_constraint WHERE convalidated AND conname = ANY ({NameArray(IntegrityHardeningCatalog.ForeignKeys.Select(f => f.Name))})"));
        Assert.Equal(["22 | 16 | 0"], await RowsAsync(database, OwnershipSql));
    }

    // ================================================================== rollback safety (Down)

    [PostgresFact]
    public async Task Pre_existing_objects_with_identical_definitions_are_reused_without_the_marker_and_kept_by_Down()
    {
        await using var probe = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
        var (hardening, previous) = Migrations(probe.NewContext());
        await using var database = await PostgresTestDatabase.CreateAsync(upToMigration: previous);
        // Created before the migration by someone else, with exactly the migration's definitions.
        await ExecAsync(database, "CREATE UNIQUE INDEX ak_customer_contract_id_customer ON public.customer_contract (id, customer_user_id)");
        await ExecAsync(database, "CREATE UNIQUE INDEX ak_contract_installment_id_contract ON public.contract_installment (id, contract_id)");
        await ExecAsync(database, """
            ALTER TABLE public.contract_collection_case ADD CONSTRAINT fk_contract_collection_case_installment_contract
                FOREIGN KEY (installment_id, contract_id) REFERENCES public.contract_installment (id, contract_id)
            """);
        var catalogBefore = await RowsAsync(database, CatalogSql);
        var keptIndexOid = Assert.Single(await RowsAsync(database, "SELECT 'public.ak_customer_contract_id_customer'::regclass::oid"));

        await using (var up = database.NewContext()) await up.GetService<IMigrator>().MigrateAsync(hardening);   // forward to the migration under test only (LegacySchemaCleanup after it is irreversible)
        Assert.Equal(hardening, (await database.NewContext().Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(["26 | 16"], await RowsAsync(database, PresenceSql));
        Assert.Equal(["25 | 14 | 0"], await RowsAsync(database, OwnershipSql));   // the three pre-existing objects are reused, not marked
        Assert.Equal([keptIndexOid], await RowsAsync(database, "SELECT 'public.ak_customer_contract_id_customer'::regclass::oid"));

        await using (var down = database.NewContext()) await down.GetService<IMigrator>().MigrateAsync(previous);

        Assert.Equal(previous, (await database.NewContext().Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(catalogBefore, await RowsAsync(database, CatalogSql));   // the pre-existing objects are still there, nothing else is
        Assert.Equal([keptIndexOid], await RowsAsync(database, "SELECT 'public.ak_customer_contract_id_customer'::regclass::oid"));
        Assert.Equal(["1 | 2"], await RowsAsync(database, PresenceSql));
    }

    [PostgresFact]
    public async Task Down_refuses_before_dropping_anything_when_a_created_object_is_used_or_changed_and_completes_once_resolved()
    {
        await using var probe = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
        var (hardening, previous) = Migrations(probe.NewContext());
        await using var database = await PostgresTestDatabase.CreateAsync(upToMigration: previous);
        var catalogBefore = await RowsAsync(database, CatalogSql);
        await using (var up = database.NewContext()) await up.GetService<IMigrator>().MigrateAsync(hardening);   // forward to the migration under test only (LegacySchemaCleanup after it is irreversible)

        // 1. Another constraint, added after the deployment, uses a key of the migration: dropping the key would break it.
        await ExecAsync(database, """
            ALTER TABLE public.installation_project ADD CONSTRAINT zz_external_project_contract_customer
                FOREIGN KEY (contract_id, customer_user_id) REFERENCES public.customer_contract (id, customer_user_id)
            """);
        var used = await Assert.ThrowsAnyAsync<Exception>(async () => { await using var down = database.NewContext(); await down.GetService<IMigrator>().MigrateAsync(previous); });
        Assert.Contains("Down refused, nothing was dropped", used.ToString());
        Assert.Contains("index ak_customer_contract_id_customer: used by", used.ToString());
        Assert.Equal(["26 | 16 | 0"], await RowsAsync(database, OwnershipSql));   // nothing was dropped
        Assert.Equal(hardening, (await database.NewContext().Database.GetAppliedMigrationsAsync()).Last());   // history still matches the schema
        await ExecAsync(database, "ALTER TABLE public.installation_project DROP CONSTRAINT zz_external_project_contract_customer");

        // 2. A marked constraint whose definition was changed afterwards is not the migration's object any more: refused as well.
        await ExecAsync(database, "ALTER TABLE public.service_subscription DROP CONSTRAINT fk_service_subscription_contract_owner");
        await ExecAsync(database, """
            ALTER TABLE public.service_subscription ADD CONSTRAINT fk_service_subscription_contract_owner
                FOREIGN KEY (contract_id) REFERENCES public.customer_contract (id)
            """);
        await ExecAsync(database, Mark("CONSTRAINT fk_service_subscription_contract_owner ON public.service_subscription"));
        var changed = await Assert.ThrowsAnyAsync<Exception>(async () => { await using var down = database.NewContext(); await down.GetService<IMigrator>().MigrateAsync(previous); });
        Assert.Contains("Down refused, nothing was dropped", changed.ToString());
        Assert.Contains("constraint fk_service_subscription_contract_owner: marked but its definition changed", changed.ToString());
        Assert.Equal(["26 | 16 | 0"], await RowsAsync(database, OwnershipSql));
        Assert.Equal(hardening, (await database.NewContext().Database.GetAppliedMigrationsAsync()).Last());

        // Resolved by the operator (the changed constraint removed): the rollback completes, history and schema agree again.
        await ExecAsync(database, "ALTER TABLE public.service_subscription DROP CONSTRAINT fk_service_subscription_contract_owner");
        await using (var down = database.NewContext()) await down.GetService<IMigrator>().MigrateAsync(previous);
        Assert.Equal(previous, (await database.NewContext().Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(["0 | 0"], await RowsAsync(database, PresenceSql));
        Assert.Equal(catalogBefore, await RowsAsync(database, CatalogSql));
    }

    [PostgresFact]
    public async Task An_interrupted_rollback_completes_on_retry_and_is_recorded_only_when_nothing_of_the_migration_is_left()
    {
        await using var probe = await PostgresTestDatabase.CreateAsync(withPendingSchema: true);
        var (hardening, previous) = Migrations(probe.NewContext());
        await using var database = await PostgresTestDatabase.CreateAsync(upToMigration: previous);
        var catalogBefore = await RowsAsync(database, CatalogSql);
        await using (var up = database.NewContext()) await up.GetService<IMigrator>().MigrateAsync(hardening);   // forward to the migration under test only (LegacySchemaCleanup after it is irreversible)

        // A Down that stopped part-way (e.g. a lock timeout): some constraints already dropped, one key already renamed to its build name.
        foreach (var fk in IntegrityHardeningCatalog.ForeignKeys.TakeLast(10))   // H18 … H26
            await ExecAsync(database, $"ALTER TABLE public.{fk.Table} DROP CONSTRAINT {fk.Name}");
        await ExecAsync(database, "ALTER TABLE public.service_request DROP CONSTRAINT fk_service_request_suspected_asset_project");   // H5 uses ak_installed_asset_id_project
        await ExecAsync(database, "ALTER INDEX public.ak_installed_asset_id_project RENAME TO ak_installed_asset_id_project__hbuild");
        Assert.Equal(hardening, (await database.NewContext().Database.GetAppliedMigrationsAsync()).Last());

        await using (var down = database.NewContext()) await down.GetService<IMigrator>().MigrateAsync(previous);

        Assert.Equal(previous, (await database.NewContext().Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(["0 | 0 | 0"], await RowsAsync(database, OwnershipSql));
        Assert.Equal(catalogBefore, await RowsAsync(database, CatalogSql));
    }
}
