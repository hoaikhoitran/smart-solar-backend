using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.Unit.InstallationWorkflow.InstallationLotRegistrationTests;

namespace SmartSolar.Tests.Integration.InstallationWorkflow;

/// <summary>
/// Material consumption and idempotent registration on a real PostgreSQL (every migration applied, the new tables included): concurrent callers on their
/// own connections, keys that survive a new application instance, the unique record per material, and atomic rollback of a failed audit. Data is SYNTHETIC.
/// </summary>
public sealed class PostgresInstallationMaterialAndIdempotencyTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(PostgresTestDatabase Database, InstallationMaterialConsumptionTests.Materials M)> WorldAsync(bool registerEquipment = true)
    {
        var (database, ctx) = await PostgresRace.WorldAsync();
        return (database, await InstallationMaterialConsumptionTests.StartedAsync(ctx, registerEquipment));
    }

    private static async Task<int> RevisionAsync(PostgresTestDatabase database, Guid projectId)
    {
        await using var db = database.NewContext();
        return (await db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Revision;
    }

    [PostgresFact]
    public async Task Concurrent_registrations_with_one_key_create_the_assets_once_and_every_caller_gets_the_result()
    {
        var (database, m) = await WorldAsync(registerEquipment: false);
        await using var _ = database;
        await using var __ = m;
        const string key = "3f9d1c2e-retry-same-key";
        AssetInput[] entries = [Lot(m.Panel, "PANEL", 12), Serialised(m.Inverter, "INVERTER", "PG-IDEM-INV")];

        var results = await PostgresRace.RaceAsync(database, 4, (db, _) => m.Ctx.Installations(db).RegisterAssetsAsync(m.Tech, m.ProjectId, entries, None, key));

        Assert.All(results, r => Assert.True(r.Succeeded, r.Message));
        await using var check = database.NewContext();
        Assert.Equal(2, await check.InstalledAssets.CountAsync(a => a.ProjectId == m.ProjectId));
        Assert.Equal(1, await check.InstallationRequestKeys.CountAsync(k => k.ProjectId == m.ProjectId));
        Assert.Equal(1, await check.InstallationEvents.CountAsync(e => e.ProjectId == m.ProjectId && e.EventType == InstallationEventTypes.AssetsRegistered));
        Assert.All(results, r => Assert.Equal(2, r.Value!.Assets.Count));
    }

    [PostgresFact]
    public async Task A_key_survives_a_new_application_instance_and_a_different_request_under_it_is_refused()
    {
        var (database, m) = await WorldAsync(registerEquipment: false);
        await using var _ = database;
        await using var __ = m;
        const string key = "restart-proof-key-0001";
        AssetInput[] entries = [Lot(m.Panel, "PANEL", 12)];
        await using (var first = database.NewContext())
            Assert.True((await m.Ctx.Installations(first).RegisterAssetsAsync(m.Tech, m.ProjectId, entries, None, key)).Succeeded);

        // "Restart": brand-new contexts and handler instances, nothing in memory carried over.
        await using (var afterRestart = database.NewContext())
        {
            var replay = await m.Ctx.Installations(afterRestart).RegisterAssetsAsync(m.Tech, m.ProjectId, entries, None, key);
            Assert.True(replay.Succeeded, replay.Message);
        }
        await using (var other = database.NewContext())
            Assert.Equal(InstallationErrorCodes.IdempotencyKeyReused,
                (await m.Ctx.Installations(other).RegisterAssetsAsync(m.Tech, m.ProjectId, [Lot(m.Panel, "PANEL", 13)], None, key)).ErrorCode);
        await using var check = database.NewContext();
        Assert.Equal(12, await check.InstalledAssets.Where(a => a.ProjectId == m.ProjectId).SumAsync(a => a.Quantity));
    }

    [PostgresFact]
    public async Task Two_first_records_of_the_same_material_commit_exactly_one()
    {
        var (database, m) = await WorldAsync();
        await using var _ = database;
        await using var __ = m;
        var revision = await RevisionAsync(database, m.ProjectId);

        var results = await PostgresRace.RaceAsync(database, 2, (db, i) => m.Ctx.Installations(db).RecordMaterialAsync(m.Tech, m.ProjectId,
            new MaterialUsageInput(revision, m.Cable.Id, i == 0 ? 35m : 25.5m, null), None));

        Assert.Single(results, r => r.Succeeded);
        Assert.Contains(Assert.Single(results, r => !r.Succeeded).ErrorCode, new[] { InstallationErrorCodes.StaleRevision, InstallationErrorCodes.MaterialAlreadyRecorded });
        await using var check = database.NewContext();
        Assert.Equal(1, await check.InstallationMaterialUsages.CountAsync(u => u.ProjectId == m.ProjectId));
        Assert.Equal(1, await check.InstallationEvents.CountAsync(e => e.ProjectId == m.ProjectId && e.EventType == InstallationEventTypes.MaterialRecorded));
    }

    [PostgresFact]
    public async Task A_material_correction_racing_the_completion_report_never_changes_materials_under_a_submitted_report()
    {
        var (database, m) = await WorldAsync();
        await using var _ = database;
        await using var __ = m;
        Assert.True((await m.Installs.RecordMaterialAsync(m.Tech, m.ProjectId, new MaterialUsageInput(await RevisionAsync(database, m.ProjectId), m.Cable.Id, 35m, null), None)).Succeeded);
        var usage = await m.Ctx.Db.InstallationMaterialUsages.AsNoTracking().SingleAsync(u => u.ProjectId == m.ProjectId);
        var revision = await RevisionAsync(database, m.ProjectId);

        var results = await PostgresRace.RaceAsync(database, 2, (db, i) => i == 0
            ? m.Ctx.Installations(db).CorrectMaterialAsync(m.Tech, m.ProjectId, usage.Id, new MaterialCorrectionInput(revision, 30m, "remeasured"), None)
                .ContinueWith(t => t.Result.ErrorCode)
            : m.Ctx.Installations(db).ReportCompletionAsync(m.Tech, m.ProjectId, "Done", revision, None).ContinueWith(t => t.Result.ErrorCode));

        Assert.Single(results, code => code is null);
        Assert.Single(results, code => code == InstallationErrorCodes.StaleRevision);
        await using var check = database.NewContext();
        var project = await check.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == m.ProjectId);
        var quantity = (await check.InstallationMaterialUsages.AsNoTracking().SingleAsync(u => u.Id == usage.Id)).Quantity;
        if (results[1] is null) Assert.Equal((InstallationStatuses.PendingCustomerAcceptance, 35m), (project.Status, quantity));
        else Assert.Equal((InstallationStatuses.InProgress, 30m), (project.Status, quantity));
        Assert.Equal(revision + 1, project.Revision);
    }

    [PostgresFact]
    public async Task A_failing_audit_insert_rolls_back_material_records_and_keyed_registrations()
    {
        var (database, m) = await WorldAsync(registerEquipment: false);
        await using var _ = database;
        await using var __ = m;
        await using (var db = database.NewContext())
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION test_fail_material_audit() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF NEW.event_type IN ('MATERIAL_RECORDED', 'ASSETS_REGISTERED') THEN RAISE EXCEPTION 'simulated audit failure'; END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER test_fail_material_audit BEFORE INSERT ON installation_event FOR EACH ROW EXECUTE FUNCTION test_fail_material_audit();
                """);
        var revision = await RevisionAsync(database, m.ProjectId);

        await Assert.ThrowsAnyAsync<Exception>(() => m.Ctx.Installations(database.NewContext()).RecordMaterialAsync(m.Tech, m.ProjectId,
            new MaterialUsageInput(revision, m.Cable.Id, 35m, null), None));
        await Assert.ThrowsAnyAsync<Exception>(() => m.Ctx.Installations(database.NewContext()).RegisterAssetsAsync(m.Tech, m.ProjectId, [Lot(m.Panel, "PANEL", 12)], None,
            "rolled-back-key-0001"));

        await using var check = database.NewContext();
        Assert.Equal(0, await check.InstallationMaterialUsages.CountAsync(u => u.ProjectId == m.ProjectId));
        Assert.Equal(0, await check.InstalledAssets.CountAsync(a => a.ProjectId == m.ProjectId));
        Assert.Equal(0, await check.InstallationRequestKeys.CountAsync());                    // the key stays free: the retry is a first attempt
        Assert.Equal(revision, await RevisionAsync(database, m.ProjectId));

        await check.Database.ExecuteSqlRawAsync("DROP TRIGGER test_fail_material_audit ON installation_event;");
        var retried = await m.Ctx.Installations(database.NewContext()).RegisterAssetsAsync(m.Tech, m.ProjectId, [Lot(m.Panel, "PANEL", 12)], None, "rolled-back-key-0001");
        Assert.True(retried.Succeeded, retried.Message);
        Assert.Equal(1, await database.NewContext().InstallationRequestKeys.CountAsync());
    }

    [PostgresFact]
    public async Task The_new_tables_have_row_level_security_and_their_constraints_refuse_invalid_rows()
    {
        var (database, m) = await WorldAsync();
        await using var _ = database;
        await using var __ = m;
        await using var db = database.NewContext();
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT count(*) FROM pg_class WHERE relname IN ('installation_material_usage','installation_request_key') AND relrowsecurity";
            Assert.Equal(2L, (long)(await cmd.ExecuteScalarAsync())!);
        }
        async Task<string?> TryAsync(string sql)
        {
            try { await db.Database.ExecuteSqlRawAsync(sql); return null; }
            catch (Npgsql.PostgresException ex) { return ex.SqlState; }
        }
        var now = "now()";
        string Insert(decimal quantity, Guid? product = null) =>
            $"INSERT INTO installation_material_usage (id, project_id, product_id, contracted, unit, quantity, recorded_by_user_id, recorded_at, updated_by_user_id, updated_at) "
            + $"VALUES ('{Guid.NewGuid()}', '{m.ProjectId}', '{product ?? m.Connector.Id}', true, 'pcs', {quantity.ToString(System.Globalization.CultureInfo.InvariantCulture)}, '{m.Tech}', {now}, '{m.Tech}', {now})";
        Assert.Equal("23514", await TryAsync(Insert(-1m)));                                   // check: quantity ≥ 0
        Assert.Null(await TryAsync(Insert(25.5m)));
        Assert.Equal("23505", await TryAsync(Insert(1m)));                                    // unique (project, product)
        Assert.Equal(25.5m, (await db.InstallationMaterialUsages.AsNoTracking().SingleAsync(u => u.ProductId == m.Connector.Id)).Quantity);   // numeric(12,3) keeps the decimal
        Assert.Equal("23514", await TryAsync(
            $"INSERT INTO installation_request_key (id, project_id, actor_user_id, operation, request_key, request_hash, result_revision, created_at) "
            + $"VALUES ('{Guid.NewGuid()}', '{m.ProjectId}', '{m.Tech}', 'SOMETHING_ELSE', 'k-00000001', 'h', 1, now())"));
    }
}
