using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;
using static SmartSolar.Tests.TestSupport.PostgresRace;

namespace SmartSolar.Tests.Integration.Persistence;

/// <summary>
/// PostgreSQL guarantees of serial registration and off-site repair (2026-12-08) on a disposable local database migrated with every migration: racing
/// bulk registrations (duplicate serials, authorized quantity, idempotent retries), racing pickups of one device, conflicting replacement approvals, the
/// partial unique indexes and checks themselves, and the migration's Down/Up. Never a shared database.
/// </summary>
public sealed class PostgresOffSiteRepairTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Migration = "20261208152909_AssetSerialAndOffSiteRepair";
    private const string Previous = "20261204044819_CustomerDomainForeignKeyNormalization";

    private static SerialBatchInput Range(SmartSolar.Modules.Catalog.Entities.Product product, string start, string end)
        => new("PANEL", product.Id, product.Brand, product.Model ?? "Model", null, new SerialRangeInput("PG", start, end));

    private static async Task<(PostgresTestDatabase Database, InstallationWorkflowTestContext Ctx, Guid ProjectId, Guid Tech, SmartSolar.Modules.Catalog.Entities.Product Panel)>
        StartedInstallationAsync()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext());
        var (_, project, tech, _) = await InstallationTests.ScheduledAsync(ctx);
        await InstallationTests.StartAsync(ctx, project.ProjectId, tech);
        var (panel, _) = await InstallationLotRegistrationTests.ContractedAsync(ctx, project.ContractId);
        return (database, ctx, project.ProjectId, tech, panel);
    }

    [PostgresFact]
    public async Task Racing_batches_with_overlapping_serials_register_each_serial_exactly_once()
    {
        var (database, ctx, projectId, tech, panel) = await StartedInstallationAsync();
        await using var _ = database;
        await using var __ = ctx;

        var results = await RaceAsync(database, 4, (db, i) => ctx.Installations(db).RegisterSerialBatchAsync(tech, projectId, Range(panel, "001", "006"), None));

        Assert.Single(results, r => r.Succeeded);
        Assert.All(results.Where(r => !r.Succeeded), r => Assert.Contains(r.ErrorCode, new[] { InstallationErrorCodes.DuplicateSerial, InstallationErrorCodes.StaleRevision }));
        await using var check = database.NewContext();
        var serials = await check.InstalledAssets.Where(a => a.ProjectId == projectId).Select(a => a.SerialNumber).ToListAsync();
        Assert.Equal(6, serials.Count);
        Assert.Equal(6, serials.Distinct().Count());
    }

    [PostgresFact]
    public async Task Racing_batches_never_exceed_the_authorized_quantity_together()
    {
        var (database, ctx, projectId, tech, panel) = await StartedInstallationAsync();
        await using var _ = database;
        await using var __ = ctx;

        // 12 authorized: two batches of 8 different serials cannot both pass.
        var results = await RaceAsync(database, 2, (db, i) => ctx.Installations(db).RegisterSerialBatchAsync(tech, projectId,
            Range(panel, i == 0 ? "001" : "101", i == 0 ? "008" : "108"), None));

        Assert.Single(results, r => r.Succeeded);
        await using var check = database.NewContext();
        Assert.Equal(8, await check.InstalledAssets.CountAsync(a => a.ProjectId == projectId));
        // The loser retried later is refused on quantity, not on a race.
        Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded,
            (await ctx.Installations(database.NewContext()).RegisterSerialBatchAsync(tech, projectId, Range(panel, "201", "208"), None)).ErrorCode);
    }

    [PostgresFact]
    public async Task Concurrent_retries_with_one_idempotency_key_create_the_batch_once()
    {
        var (database, ctx, projectId, tech, panel) = await StartedInstallationAsync();
        await using var _ = database;
        await using var __ = ctx;

        var results = await RaceAsync(database, 3, (db, i) => ctx.Installations(db).RegisterSerialBatchAsync(tech, projectId, Range(panel, "01", "05"), None, "pg-retry-0001"));

        Assert.All(results, r => Assert.True(r.Succeeded || r.ErrorCode == InstallationErrorCodes.StaleRevision, r.ErrorCode));
        Assert.Contains(results, r => r.Succeeded);
        await using var check = database.NewContext();
        Assert.Equal(5, await check.InstalledAssets.CountAsync(a => a.ProjectId == projectId));
        Assert.Equal(1, await check.InstallationRequestKeys.CountAsync(k => k.ProjectId == projectId));
    }

    [PostgresFact]
    public async Task Racing_pickups_of_one_device_leave_exactly_one_active_off_site_repair()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var inputs = new List<PickupItemInput>();
        for (var i = 0; i < 3; i++) inputs.Add(await OffSiteRepairTests.ItemAsync(ctx, o, 0));

        var results = await RaceAsync(database, 3, (db, i) => ctx.Pickups(db).CreateAsync(o.H.TechnicianId, o.VisitId, OffSiteRepairTests.Pickup(inputs[i]), None));

        Assert.Single(results, r => r.Succeeded);
        Assert.All(results.Where(r => !r.Succeeded), r => Assert.Contains(r.ErrorCode,
            new[] { AfterSalesErrorCodes.EquipmentAlreadyOffSite, AfterSalesErrorCodes.StaleRevision }));
        await using var check = database.NewContext();
        Assert.Equal(1, await check.EquipmentPickupItems.CountAsync(i => i.AssetId == o.Devices[0].Id && i.Status == PickupItemStatuses.UnderRepair));
        Assert.Equal(1, await check.EquipmentPickupReceipts.CountAsync());
        // The losers' photos were rolled back with them: only the winner's two evidence rows exist.
        Assert.Equal(2, await check.ServiceEvidence.CountAsync(e => e.Caption!.StartsWith("pickup ")));
    }

    [PostgresFact]
    public async Task Racing_approvals_of_one_replacement_serial_for_two_devices_keep_it_unique()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx, deviceCount: 2);
        var receipt = await OffSiteRepairTests.PickedUpAsync(ctx, o, count: 2);
        ctx.Clock.Now = Later(15).ToUniversalTime();
        // 2026-12-14: both repairs failed first (the backend decides the free replacement there); then the Manager registers the devices.
        await OffSiteRepairTests.NotRepairedAsync(ctx, o.H.ManagerId, receipt.Items[0].PickupItemId);
        await OffSiteRepairTests.NotRepairedAsync(ctx, o.H.ManagerId, receipt.Items[1].PickupItemId);
        var evidence = new[] { await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, FilePurposes.ServiceEvidence),
            await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, FilePurposes.ServiceEvidence) };
        // Two different requests would also race on the serial; here the two devices are on one receipt (the request row serialises them too).
        var results = await RaceAsync(database, 2, (db, i) => ctx.Pickups(db).ApproveReplacementAsync(o.H.ManagerId, receipt.Items[i].PickupItemId,
            new ReplacementApprovalInput("Jinko", "Tiger Neo", "PG-R-1", "550 W", "RMA", evidence[i]), None));

        Assert.Single(results, r => r.Succeeded);
        Assert.All(results.Where(r => !r.Succeeded), r => Assert.Contains(r.ErrorCode, new[] { AfterSalesErrorCodes.DuplicateSerial, AfterSalesErrorCodes.StaleRevision }));
        await using var check = database.NewContext();
        Assert.Equal(1, await check.EquipmentPickupItems.CountAsync(i => i.ReplacementSerialNumber == "PG-R-1"));
    }

    [PostgresFact]
    public async Task The_database_itself_refuses_a_second_active_pickup_of_a_device_and_an_incomplete_return()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        await OffSiteRepairTests.PickedUpAsync(ctx, o);

        await using var db = database.NewContext();
        var item = await db.EquipmentPickupItems.AsNoTracking().SingleAsync();
        var copy = await db.EquipmentPickupItems.AsNoTracking().SingleAsync();
        copy.Id = Guid.NewGuid();
        copy.EquipmentPhotoEvidenceId = (await db.ServiceEvidence.AsNoTracking().FirstAsync(e => e.Caption == "on site")).Id;
        copy.SerialLabelEvidenceId = (await db.ServiceEvidence.AsNoTracking().OrderBy(e => e.AddedAt).LastAsync(e => e.Caption == "on site")).Id;
        db.EquipmentPickupItems.Add(copy);
        var duplicate = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("ux_equipment_pickup_item_active_asset", (duplicate.InnerException as PostgresException)?.ConstraintName ?? duplicate.InnerException?.Message);

        await using var raw = new NpgsqlConnection(database.ConnectionString);
        await raw.OpenAsync();
        await using var returned = new NpgsqlCommand($"UPDATE equipment_pickup_item SET status = 'RETURNED' WHERE id = '{item.Id}'", raw);
        var check = await Assert.ThrowsAsync<PostgresException>(() => returned.ExecuteNonQueryAsync());
        Assert.Equal("ck_equipment_pickup_item_returned", check.ConstraintName);
        await using var orphan = new NpgsqlCommand($"UPDATE equipment_pickup_item SET replacement_serial_number = 'X' WHERE id = '{item.Id}'", raw);
        Assert.Equal("ck_equipment_pickup_item_replacement", (await Assert.ThrowsAsync<PostgresException>(() => orphan.ExecuteNonQueryAsync())).ConstraintName);
    }

    [PostgresFact]
    public async Task The_migration_rolls_back_to_the_previous_schema_and_applies_again()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var db = database.NewContext();
        var migrator = db.GetService<IMigrator>();
        Assert.Equal(PostgresTestDatabase.LatestMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());

        await migrator.MigrateAsync(Previous);
        Assert.False(await db.Database.SqlQueryRaw<bool>("SELECT to_regclass('public.equipment_pickup_item') IS NOT NULL AS \"Value\"").SingleAsync());
        Assert.False(await db.Database.SqlQueryRaw<bool>("SELECT to_regclass('public.equipment_pickup_receipt') IS NOT NULL AS \"Value\"").SingleAsync());

        await migrator.MigrateAsync(Migration);
        Assert.True(await db.Database.SqlQueryRaw<bool>("SELECT to_regclass('public.equipment_pickup_receipt') IS NOT NULL AS \"Value\"").SingleAsync());
        Assert.Equal(PostgresTestDatabase.MigrationsAfterAssetSerial, await db.Database.GetPendingMigrationsAsync());   // later migrations are not this test's subject
        await migrator.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    // ================================================================== owner rules of 2026-12-08

    [PostgresFact]
    public async Task Racing_individual_and_bulk_registrations_never_exceed_the_authorized_quantity_together()
    {
        var (database, ctx, projectId, tech, panel) = await StartedInstallationAsync();
        await using var _ = database;
        await using var __ = ctx;
        Assert.True((await ctx.Installations().RegisterSerialBatchAsync(tech, projectId, Range(panel, "001", "009"), None)).Succeeded);

        // 9 registered, 3 authorized left: one individual + one batch of 3 cannot both pass.
        var results = await RaceAsync(database, 2, (db, i) => i == 0
            ? ctx.Installations(db).RegisterAssetsAsync(tech, projectId, [InstallationLotRegistrationTests.Serialised(panel, "PANEL", "PG-SINGLE")], None)
            : ctx.Installations(db).RegisterSerialBatchAsync(tech, projectId, Range(panel, "101", "103"), None));

        Assert.Single(results, r => r.Succeeded);
        await using var check = database.NewContext();
        Assert.True(await check.InstalledAssets.Where(a => a.ProjectId == projectId).SumAsync(a => a.Quantity) <= 12);
    }

    [PostgresFact]
    public async Task Racing_identifications_of_one_lot_never_create_more_units_than_the_lot_had()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var (h, lot) = await LotReplacementTests.HandedOverWithLotAsync(ctx);
        var request = await ctx.FaultAsync(h, "Panel check", lot);
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(3));
        var inputs = new List<DeviceIdentificationInput>();
        for (var i = 0; i < 4; i++)
            inputs.Add(new DeviceIdentificationInput(lot, $"PG-ID-{i}", await ctx.Installation.VerifiedFileAsync(h.TechnicianId, FilePurposes.ServiceEvidence),
                await ctx.Installation.VerifiedFileAsync(h.TechnicianId, FilePurposes.ServiceEvidence)));

        var results = await RaceAsync(database, 4, (db, i) => ctx.Pickups(db).IdentifyDeviceAsync(h.TechnicianId, visit, inputs[i], None));

        Assert.Contains(results, r => r.Succeeded);
        Assert.All(results.Where(r => !r.Succeeded), r => Assert.Equal(AfterSalesErrorCodes.StaleRevision, r.ErrorCode));
        await using var check = database.NewContext();
        var panels = await check.InstalledAssets.Where(a => a.ProjectId == h.ProjectId && a.AssetType == "PANEL").ToListAsync();
        Assert.Equal(12, panels.Sum(a => a.Quantity));                       // never a 13th panel
        Assert.Equal(results.Count(r => r.Succeeded), panels.Count(a => a.SerialNumber != null));
    }

    [PostgresFact]
    public async Task Concurrent_not_repaired_submissions_record_the_failure_once()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var receipt = await OffSiteRepairTests.PickedUpAsync(ctx, o);
        ctx.Clock.Now = Later(15).ToUniversalTime();
        var evidence = new List<Guid>();
        for (var i = 0; i < 3; i++) evidence.Add(await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, FilePurposes.ServiceEvidence));

        var results = await RaceAsync(database, 3, (db, i) => ctx.Pickups(db).RecordOutcomeAsync(o.H.ManagerId, receipt.Items[0].PickupItemId,
            new OffSiteOutcomeInput("NOT_REPAIRED", null, null, evidence[i], "Retained by the manufacturer"), None));

        Assert.Contains(results, r => r.Succeeded);
        Assert.All(results.Where(r => !r.Succeeded), r => Assert.Equal(AfterSalesErrorCodes.StaleRevision, r.ErrorCode));
        await using var check = database.NewContext();
        // 2026-12-12: a failed repair starts no replacement by itself; the failure (with its eligibility re-evaluation) is recorded exactly once.
        Assert.Equal(1, await check.AfterSalesEvents.CountAsync(e => e.EventType == "OFF_SITE_REPAIR_FAILED"));
        Assert.Equal(1, await check.ServiceEvidence.CountAsync(e => e.Caption!.StartsWith("repair failed")));
    }

    [PostgresFact]
    public async Task A_working_schedule_change_and_a_visit_assignment_racing_for_the_same_time_never_both_win()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var h = await ctx.HandedOverAsync();
        var fault = await ctx.FaultAsync(h, "Daytime check");
        var manager = await ctx.Installation.Scheduling.Inner.SeedUserAsync("Scheduling manager");
        var weekdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday };
        // Narrowed to 08:00–10:00 while a 09:00–11:00 visit is being assigned.
        var narrow = new SmartSolar.Modules.Scheduling.PreSurveyAppointments.SetWorkingScheduleCommand(h.TechnicianId, false,
            weekdays.Select(d => new SmartSolar.Modules.Scheduling.PreSurveyAppointments.WorkingPeriodInput(d, new TimeOnly(8, 0), new TimeOnly(10, 0))).ToList(), manager.Id);
        var startsAt = Later(6, 9);

        var results = await RaceAsync(database, 2, async (db, i) =>
        {
            if (i == 0)
            {
                var u = ctx.Installation.SchedulingWithInstallations(db);
                var admin = new SmartSolar.Modules.Scheduling.PreSurveyAppointments.AdminTechnicianHandlers(u, ctx.Installation.Scheduling.Assignments(u),
                    ctx.Installation.Scheduling.Calendar, ctx.Installation.Scheduling.Options, ctx.Clock);
                return (await admin.SetWorkingScheduleAsync(narrow, None)).Succeeded;
            }
            return (await ctx.Manager(db).ScheduleVisitAsync(h.AdminId, fault.RequestId,
                new ScheduleVisitInput(h.TechnicianId, startsAt, startsAt.AddHours(2), null, fault.Revision), None)).Succeeded;
        });

        Assert.False(results[0] && results[1], "the narrowed schedule and the 09:00–11:00 visit cannot both be stored");
        Assert.True(results[0] || results[1]);
        await using var check = database.NewContext();
        var visitStored = await check.ServiceVisits.AnyAsync(v => v.RequestId == fault.RequestId);
        var narrowed = await check.TechnicianWorkingPeriods.AnyAsync(p => p.TechnicianUserId == h.TechnicianId && p.EndTime == new TimeOnly(10, 0));
        Assert.False(visitStored && narrowed);
    }

    // ================================================================== non-functional measurements (recorded in the test output)

    [PostgresFact]
    public async Task NFR_a_500_serial_batch_registers_atomically_and_a_500_device_installation_is_listed_page_by_page()
    {
        var (database, ctx, projectId, tech, panel) = await StartedInstallationAsync();
        await using var _ = database;
        await using var __ = ctx;
        // Synthetic large roof: the contract's panel line is raised to 500 units in this throwaway database only.
        var quotationId = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == (ctx.Db.InstallationProjects.Single(p => p.Id == projectId).ContractId))).QuotationId;
        await ctx.Db.QuotationLines.Where(l => l.QuotationId == quotationId && l.ProductId == panel.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.Quantity, 500m));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var registered = await ctx.Installations().RegisterSerialBatchAsync(tech, projectId, new SerialBatchInput("PANEL", panel.Id, panel.Brand, panel.Model ?? "M", null,
            new SerialRangeInput("NFR", "000001", "000500")), None);
        var registerMs = watch.ElapsedMilliseconds;
        Assert.True(registered.Succeeded, registered.Message);
        Assert.Equal(500, await ctx.Db.InstalledAssets.CountAsync(a => a.ProjectId == projectId));

        // A 501st unit is refused and nothing is written (atomic).
        Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded, (await ctx.Installations().RegisterSerialBatchAsync(tech, projectId,
            new SerialBatchInput("PANEL", panel.Id, panel.Brand, panel.Model ?? "M", ["NFR-EXTRA"], null), None)).ErrorCode);

        var lookup = new EquipmentLookupHandlers(new SmartSolar.Infrastructure.Persistence.AfterSales.AfterSalesUnitOfWork(database.NewContext()), ctx.Scheduling.Calendar);
        watch.Restart();
        var pages = 0;
        for (var page = 1; ; page++)
        {
            var result = (await lookup.PageAsync(new EquipmentFilter(null, null, null, projectId, null, null, null),
                new SmartSolar.Modules.Common.Paging.PageRequest(page, SmartSolar.Modules.Common.Paging.PageRequest.MaxPageSize), None)).Value!;
            pages++;
            if (page >= result.TotalPages) break;
        }
        var listMs = watch.ElapsedMilliseconds;
        watch.Restart();
        var search = (await lookup.PageAsync(new EquipmentFilter("NFR000250", null, null, null, null, null, null), new SmartSolar.Modules.Common.Paging.PageRequest(1, 20), None)).Value!;
        var searchMs = watch.ElapsedMilliseconds;
        Assert.Equal(1, search.TotalItems);
        Assert.Equal(5, pages);                                   // 500 devices in 5 requests of 100, never 500 requests
        Console.WriteLine($"NFR: register 500 serials {registerMs} ms; list 500 devices in {pages} pages {listMs} ms; serial search {searchMs} ms");
        Assert.True(registerMs < 15_000, $"500-serial batch took {registerMs} ms");
        Assert.True(listMs < 5_000, $"listing took {listMs} ms");
    }
}
