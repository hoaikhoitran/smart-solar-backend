using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.PreSurvey.Entities;
using SmartSolar.Modules.PreSurvey.Enums;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;
using static SmartSolar.Tests.TestSupport.PostgresRace;

namespace SmartSolar.Tests.Integration.Persistence;

/// <summary>
/// PostgreSQL guarantees of the replacement purchase on a disposable local database. 20261218075528_OnSiteReplacementPurchaseOrigin: racing purchases of one
/// device, one open purchase per device across the off-site and on-site origins, the origin check, the rolling-deploy trigger for the previous API, the
/// backfill and the guarded Down. 20261221153405_ReplacementSurveyReuse: the reused survey report without an appointment (checks, reuse FK, direct survey
/// request FK), the quotation built on it, an older purchase completed by reuse with its appointment cancelled, several purchases without any calendar
/// hold, and the guarded Down. Never a shared database. Data is SYNTHETIC.
/// </summary>
public sealed class PostgresOnSiteReplacementPurchaseTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Migration = "20261218075528_OnSiteReplacementPurchaseOrigin";
    private const string Previous = "20261218044225_SelectedSimulationAlgorithmVersionLength";
    private const string Reuse = "20261221153405_ReplacementSurveyReuse";

    private static SurveyRequest Purchase(SurveyRequest like, Guid serviceRequestId, Guid? assetId, Guid? pickupItemId, Guid? serviceItemId = null,
        string source = SurveyRequestSources.ReplacementPurchase)
        => new()
        {
            Id = Guid.NewGuid(), PropertySiteId = like.PropertySiteId, Source = source, Status = SurveyRequestStatus.Scheduled, SubmittedAt = like.SubmittedAt,
            OriginServiceRequestId = source == SurveyRequestSources.ReplacementPurchase ? serviceRequestId : null, OriginAssetId = assetId,
            OriginPickupItemId = pickupItemId, OriginServiceItemId = serviceItemId,
        };

    private static async Task<PostgresException> RefusedAsync(PostgresTestDatabase database, SurveyRequest row)
    {
        await using var db = database.NewContext();
        db.SurveyRequests.Add(row);
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        return Assert.IsType<PostgresException>(error.InnerException);
    }

    [PostgresFact]
    public async Task Racing_purchases_of_one_device_open_exactly_one_and_a_second_device_opens_without_any_appointment()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var v = await OnSiteReplacementPurchaseTests.MaintenanceVisitAsync(ctx, damaged: 2);
        var tech = v.H.TechnicianId;
        for (var i = 0; i < 2; i++) Assert.True((await ctx.OnSite().RecordDamageAsync(tech, v.VisitId, OnSiteReplacementPurchaseTests.Damage(v, i), None)).Succeeded);

        var results = await RaceAsync(database, 3, (db, i) => ctx.OnSite(db).StartAsync(tech, v.VisitId, v.Panels[0].Id, OnSiteReplacementPurchaseTests.Agreed(v), None));

        Assert.Single(results, r => r.Succeeded && r.Value!.Created);
        Assert.All(results.Where(r => !(r.Succeeded && r.Value!.Created)), r => Assert.True(r.Succeeded ? !r.Value!.Created : r.ErrorCode == AfterSalesErrorCodes.StaleRevision,
            r.ErrorCode + " " + r.Message));
        await using (var check = database.NewContext())
            Assert.Equal(1, await check.SurveyRequests.CountAsync(s => s.OriginAssetId == v.Panels[0].Id));

        // A second device during the same visit: no calendar hold for either purchase (no appointment, so no no-overlap exclusion to meet).
        var second = await ctx.OnSite().StartAsync(tech, v.VisitId, v.Panels[1].Id, OnSiteReplacementPurchaseTests.Agreed(v, 1), None);
        Assert.True(second.Succeeded, second.ErrorCode + " " + second.Message);
        await using (var check = database.NewContext())
        {
            var purchases = await check.SurveyRequests.AsNoTracking().Where(s => s.Source == SurveyRequestSources.ReplacementPurchase).Select(s => s.Id).ToListAsync();
            Assert.Equal(2, purchases.Count);
            Assert.False(await check.TechnicianAppointments.AnyAsync(a => a.SurveyRequestId != null && purchases.Contains(a.SurveyRequestId.Value)));
            Assert.Equal(2, await check.OnSiteSurveyReports.CountAsync(r => purchases.Contains(r.SurveyRequestId) && r.AppointmentId == null && r.ReusedFromReportId != null));
            // A racer's rolled-back attempt leaves nothing behind: one report and its obstacles per purchase only.
            Assert.Equal(2, await check.OnSiteSurveyReports.CountAsync(r => r.ReusedFromReportId != null));
        }
    }

    [PostgresFact]
    public async Task One_open_purchase_per_device_holds_across_origins_and_the_trigger_serves_the_previous_API()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var (o, item) = await OffSiteReturnClosureTests.UnrepairedReturnAuthorizedAsync(ctx);
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        var started = await ctx.Pickups().StartReplacementPurchaseAsync(o.H.TechnicianId, visit, item, [], None);
        Assert.True(started.Succeeded, started.Message);
        await using var db = database.NewContext();
        var pickup = await db.EquipmentPickupItems.AsNoTracking().SingleAsync(i => i.Id == item);
        var offSite = await db.SurveyRequests.AsNoTracking().SingleAsync(s => s.Id == started.Value!.SurveyRequestId);
        Assert.Equal(((Guid?)pickup.AssetId, (Guid?)pickup.ServiceItemId), (offSite.OriginAssetId, offSite.OriginServiceItemId));   // the new API names both

        // The device already has an open (off-site) purchase: an on-site one is refused by the per-device index.
        var duplicate = await RefusedAsync(database, Purchase(offSite, o.RequestId, pickup.AssetId, null, pickup.ServiceItemId));
        Assert.Equal((PostgresErrorCodes.UniqueViolation, "ux_survey_request_open_replacement_purchase_asset"), (duplicate.SqlState, duplicate.ConstraintName));

        // The origin check (closed rows, so no open-row unique index applies): a purchase names its request and device; other sources carry no purchase origin.
        foreach (var row in new[] { Purchase(offSite, o.RequestId, null, null), Purchase(offSite, o.RequestId, pickup.AssetId, null, source: SurveyRequestSources.DirectBooking),
                     Purchase(offSite, o.RequestId, null, null, pickup.ServiceItemId, source: SurveyRequestSources.DirectBooking) })
        {
            row.Status = SurveyRequestStatus.Cancelled;
            var violation = await RefusedAsync(database, row);
            Assert.Equal((PostgresErrorCodes.CheckViolation, "ck_survey_request_replacement_origin"), (violation.SqlState, violation.ConstraintName));
        }

        // The previous API: the purchase is withdrawn, then it inserts a pickup-based purchase without the new columns: the trigger fills them.
        await db.SurveyRequests.Where(s => s.Id == offSite.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SurveyRequestStatus.Cancelled));
        var legacy = Purchase(offSite, o.RequestId, null, item);
        db.SurveyRequests.Add(legacy);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var filled = await db.SurveyRequests.AsNoTracking().SingleAsync(s => s.Id == legacy.Id);
        Assert.Equal(((Guid?)pickup.AssetId, (Guid?)pickup.ServiceItemId), (filled.OriginAssetId, filled.OriginServiceItemId));

        // An on-site purchase opened by the new API while no purchase is open; the previous API then retrying for the pickup gets a plain error from the trigger
        // (never the unique violation its race handling would retry forever).
        await db.SurveyRequests.Where(s => s.Id == legacy.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SurveyRequestStatus.Cancelled));
        db.SurveyRequests.Add(Purchase(offSite, o.RequestId, pickup.AssetId, null, pickup.ServiceItemId));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var refused = await RefusedAsync(database, Purchase(offSite, o.RequestId, null, item));
        Assert.Equal(PostgresErrorCodes.RaiseException, refused.SqlState);
        Assert.Contains("already open (opened on site)", refused.MessageText);
        Assert.Equal(1, await db.SurveyRequests.CountAsync(s => s.OriginAssetId == pickup.AssetId && s.Status != SurveyRequestStatus.Cancelled));
    }

    [PostgresFact]
    public async Task Up_backfills_pickup_purchases_and_Down_refuses_while_an_on_site_purchase_exists()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        Guid purchaseId, assetId, serviceItemId, requestId;
        await using (var ctx = AfterSalesTestContext.CreateOn(database.NewContext()))
        {
            var (o, item) = await OffSiteReturnClosureTests.UnrepairedReturnAuthorizedAsync(ctx);
            var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
            purchaseId = (await ctx.Pickups().StartReplacementPurchaseAsync(o.H.TechnicianId, visit, item, [], None)).Value!.SurveyRequestId;
            var pickup = await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync(i => i.Id == item);
            (assetId, serviceItemId, requestId) = (pickup.AssetId, pickup.ServiceItemId, o.RequestId);
            // The previous versions held a purchase without its survey yet (the reused report without an appointment did not exist).
            var reports = ctx.Db.OnSiteSurveyReports.Where(r => r.SurveyRequestId == purchaseId);
            await ctx.Db.OnSiteSurveyObstacles.Where(x => reports.Any(r => r.Id == x.ReportId)).ExecuteDeleteAsync();
            await reports.ExecuteDeleteAsync();
        }

        // The data a deployment of the previous version held (no origin device / item columns), then this migration: the existing purchase is backfilled.
        await database.RewindToSchemaAsync(Previous);
        await using (var up = database.NewContext())
        {
            await up.Database.MigrateAsync();
            Assert.Equal(PostgresTestDatabase.LatestMigration, (await up.Database.GetAppliedMigrationsAsync()).Last());
            var backfilled = await up.SurveyRequests.AsNoTracking().SingleAsync(s => s.Id == purchaseId);
            Assert.Equal(((Guid?)assetId, (Guid?)serviceItemId), (backfilled.OriginAssetId, backfilled.OriginServiceItemId));

            // An on-site purchase (no pickup) cannot be represented by the previous schema: Down refuses and nothing changes.
            await up.SurveyRequests.Where(s => s.Id == purchaseId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SurveyRequestStatus.Cancelled));
            up.SurveyRequests.Add(Purchase(backfilled, requestId, assetId, null, serviceItemId));
            await up.SaveChangesAsync();
        }
        await using (var down = database.NewContext())
        {
            // The survey reuse migration reverts first (no report without an appointment here); then the origin migration refuses.
            var refused = await Record.ExceptionAsync(() => down.GetService<IMigrator>().MigrateAsync(Previous));
            Assert.Contains("on-site replacement purchases", refused?.ToString());
        }
        await using (var after = database.NewContext())
        {
            Assert.Equal(Migration, (await after.Database.GetAppliedMigrationsAsync()).Last());
            Assert.Equal(1, await after.SurveyRequests.CountAsync(s => s.OriginPickupItemId == null && s.Source == SurveyRequestSources.ReplacementPurchase));

            // Without on-site purchases, Down / Up round-trips: the pickup-based purchase keeps its pickup and is backfilled again.
            await after.SurveyRequests.Where(s => s.OriginPickupItemId == null && s.Source == SurveyRequestSources.ReplacementPurchase).ExecuteDeleteAsync();
            await after.GetService<IMigrator>().MigrateAsync(Previous);
            Assert.Equal(Previous, (await after.Database.GetAppliedMigrationsAsync()).Last());
        }
        await using (var again = database.NewContext())
        {
            await again.Database.MigrateAsync();
            Assert.Empty(await again.Database.GetPendingMigrationsAsync());
            var purchase = await again.SurveyRequests.AsNoTracking().SingleAsync(s => s.Id == purchaseId);
            Assert.Equal(((Guid?)assetId, (Guid?)serviceItemId), (purchase.OriginAssetId, purchase.OriginServiceItemId));
        }
    }

    [PostgresFact]
    public async Task The_reused_survey_satisfies_the_report_and_quotation_constraints_and_the_new_checks_refuse_what_they_should()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var v = await OnSiteReplacementPurchaseTests.MaintenanceVisitAsync(ctx);
        var tech = v.H.TechnicianId;
        Assert.True((await ctx.OnSite().RecordDamageAsync(tech, v.VisitId, OnSiteReplacementPurchaseTests.Damage(v), None)).Succeeded);

        // ck_onsite_survey_report_completed, the appointment-or-reuse check, the reuse FK and the direct survey request FK accept the purchase's report.
        var purchase = await ctx.OnSite().StartAsync(tech, v.VisitId, v.Panels[0].Id, OnSiteReplacementPurchaseTests.Agreed(v), None);
        Assert.True(purchase.Succeeded, purchase.ErrorCode + " " + purchase.Message);
        var first = purchase.Value!;

        // The quotation → report composite key (same survey request) accepts the cart built on it.
        var catalog = await AutomaticQuotationFixture.SeedCatalogAsync(ctx.Installation);
        var quotations = ctx.Installation.Quotations();
        var cart = (await quotations.CreateCartAsync(tech, first.SurveyRequestId, "Replacement panel", None)).Value!;
        cart = (await quotations.AddCartLineAsync(tech, cart.QuotationId, cart.Revision, catalog.Panel.Id, 1m, None)).Value!;
        var issued = await quotations.IssueCartAsync(tech, cart.QuotationId, cart.Revision, None);
        Assert.True(issued.Succeeded, issued.ErrorCode + " " + issued.Message);

        await using var db = database.NewContext();
        var report = await db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == first.SurveyRequestId);
        Assert.Equal(((Guid?)null, 1, SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyStatuses.Completed), (report.AppointmentId, report.Version, report.Status));
        Assert.Equal(report.Id, (await db.Quotations.AsNoTracking().SingleAsync(q => q.Id == cart.QuotationId)).OnSiteSurveyReportId);

        // Each new rule refuses a row it must refuse (each statement in its own savepoint-free transaction: the row is refused, nothing else changes).
        async Task<PostgresException> Refused(string sql)
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql));
            return error;
        }
        var columns = "survey_request_id, technician_user_id, status, version, revision, started_at, completed_at, created_at, updated_at";
        string Row(Guid surveyRequestId, string status, string reuse) => $"""
            INSERT INTO onsite_survey_report (id, {columns}, appointment_id, reused_from_report_id, reused_from_version)
            VALUES (gen_random_uuid(), '{surveyRequestId}', '{tech}', '{status}', 1, 1, now(), now(), now(), now(), NULL, {reuse})
            """;
        var other = await db.SurveyRequests.AsNoTracking().SingleAsync(s => s.Id == first.SurveyRequestId);
        var spare = new SurveyRequest
        {
            Id = Guid.NewGuid(), PropertySiteId = other.PropertySiteId, Source = SurveyRequestSources.DirectBooking, Status = SurveyRequestStatus.Completed,
            SubmittedAt = other.SubmittedAt,
        };
        db.SurveyRequests.Add(spare);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Equal("ck_onsite_survey_report_appointment_or_reuse", (await Refused(Row(spare.Id, "COMPLETED", "NULL, NULL"))).ConstraintName);
        Assert.Equal("ck_onsite_survey_report_appointment_or_reuse", (await Refused(Row(spare.Id, "IN_PROGRESS", $"'{report.ReusedFromReportId}', 1"))).ConstraintName);
        Assert.Equal("ck_onsite_survey_report_reuse_paired", (await Refused(Row(spare.Id, "COMPLETED", $"'{report.ReusedFromReportId}', NULL"))).ConstraintName);
        Assert.Equal("ck_onsite_survey_report_reuse_version", (await Refused(Row(spare.Id, "COMPLETED", $"'{report.ReusedFromReportId}', 0"))).ConstraintName);
        Assert.Equal("fk_onsite_survey_report_reused_from", (await Refused(Row(spare.Id, "COMPLETED", $"'{Guid.NewGuid()}', 1"))).ConstraintName);
        Assert.Equal("fk_onsite_survey_report_survey_request", (await Refused(Row(Guid.NewGuid(), "COMPLETED", $"'{report.ReusedFromReportId}', 1"))).ConstraintName);
        Assert.Equal("ck_onsite_survey_report_reuse_not_self", (await Refused($"""
            UPDATE onsite_survey_report SET reused_from_report_id = id WHERE id = '{report.Id}'
            """)).ConstraintName);
        // The reused original can never be deleted while a purchase names it; the purchase's request neither.
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, (await Refused($"DELETE FROM onsite_survey_report WHERE id = '{report.ReusedFromReportId}'")).SqlState);
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, (await Refused($"DELETE FROM survey_request WHERE id = '{first.SurveyRequestId}'")).SqlState);
        // The second report of a purchase is refused by the one-report-per-request index.
        Assert.Equal(PostgresErrorCodes.UniqueViolation, (await Refused(Row(first.SurveyRequestId, "COMPLETED", $"'{report.ReusedFromReportId}', 1"))).SqlState);
    }

    [PostgresFact]
    public async Task An_older_purchase_is_completed_by_reuse_and_its_cancelled_appointment_frees_the_technician()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var v = await OnSiteReplacementPurchaseTests.MaintenanceVisitAsync(ctx);
        var tech = v.H.TechnicianId;
        Assert.True((await ctx.OnSite().RecordDamageAsync(tech, v.VisitId, OnSiteReplacementPurchaseTests.Damage(v), None)).Succeeded);
        var (survey, appointment) = await ReplacementPurchaseSurveyReuseTests.LegacyPurchaseAsync(ctx, v);

        // Racing completions (two taps / two devices of the technician): one completes, the others see it completed or retry; never two reports.
        var results = await RaceAsync(database, 3, (db, i) => ctx.Installation.OnSite(db).ConfirmReplacementCompatibilityAsync(tech, appointment.Id,
            new SmartSolar.Modules.OnSiteSurveys.ReplacementCompatibilityInput([]), None));

        Assert.Contains(results, r => r.Succeeded);
        Assert.All(results, r => Assert.True(r.Succeeded || r.ErrorCode is SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyErrorCodes.StaleRevision
            or SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyErrorCodes.AppointmentNotFound, r.ErrorCode + " " + r.Message));
        await using var check = database.NewContext();
        var report = await check.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == survey.Id);
        Assert.Equal(((Guid?)null, SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyStatuses.Completed), (report.AppointmentId, report.Status));
        Assert.NotNull(report.ReusedFromReportId);
        var cancelled = await check.TechnicianAppointments.AsNoTracking().SingleAsync(a => a.Id == appointment.Id);
        Assert.Equal(SmartSolar.Modules.Scheduling.Constants.AppointmentStatuses.Cancelled, cancelled.Status);
        Assert.Equal(SurveyRequestStatus.Completed, (await check.SurveyRequests.AsNoTracking().SingleAsync(s => s.Id == survey.Id)).Status);
        Assert.Equal(3, await check.AfterSalesEvents.CountAsync(e => e.EventType == SmartSolar.Modules.OnSiteSurveys.ReplacementSurveyReuse.ReusedEvent));

        // The cancelled hour is free again under the no-overlap exclusion: another appointment of the technician fits in it.
        var hold = new SmartSolar.Modules.Scheduling.Entities.TechnicianAppointment
        {
            Id = Guid.NewGuid(), AppointmentType = appointment.AppointmentType, SurveyRequestId = null, PropertySiteId = appointment.PropertySiteId,
            OperationalZoneId = appointment.OperationalZoneId, StartsAt = appointment.StartsAt, EndsAt = appointment.EndsAt,
            ReservedTechnicianUserId = tech, AssignedTechnicianUserId = tech, Status = SmartSolar.Modules.Scheduling.Constants.AppointmentStatuses.Accepted,
            AssignmentSource = appointment.AssignmentSource, BookedByUserId = tech, BookedAt = appointment.BookedAt, AcceptedAt = appointment.AcceptedAt,
            AssignedAt = appointment.AssignedAt, CreatedAt = appointment.CreatedAt, UpdatedAt = appointment.UpdatedAt,
        };
        check.TechnicianAppointments.Add(hold);
        var freed = await Record.ExceptionAsync(() => check.SaveChangesAsync());
        Assert.True(freed is null || freed.InnerException is not PostgresException { SqlState: PostgresErrorCodes.ExclusionViolation }, freed?.ToString());
    }

    [PostgresFact]
    public async Task The_survey_reuse_migration_keeps_existing_reports_and_its_Down_refuses_while_a_reused_report_without_appointment_exists()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        Guid legacySurvey, appointmentId;
        await using (var ctx = AfterSalesTestContext.CreateOn(database.NewContext()))
        {
            // The production shape before this migration: an older purchase waiting on its accepted appointment with a started (IN_PROGRESS) report.
            var v = await OnSiteReplacementPurchaseTests.MaintenanceVisitAsync(ctx);
            Assert.True((await ctx.OnSite().RecordDamageAsync(v.H.TechnicianId, v.VisitId, OnSiteReplacementPurchaseTests.Damage(v), None)).Succeeded);
            var (survey, appointment) = await ReplacementPurchaseSurveyReuseTests.LegacyPurchaseAsync(ctx, v);
            Assert.True((await ctx.Installation.OnSite().StartAsync(v.H.TechnicianId, appointment.Id, None)).Succeeded);
            (legacySurvey, appointmentId) = (survey.Id, appointment.Id);
        }

        await database.RewindToSchemaAsync(Migration);
        await using (var up = database.NewContext())
        {
            await up.Database.MigrateAsync();
            Assert.Equal(Reuse, (await up.Database.GetAppliedMigrationsAsync()).Last());
            var kept = await up.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == legacySurvey);
            Assert.Equal(((Guid?)appointmentId, (Guid?)null, (int?)null), (kept.AppointmentId, kept.ReusedFromReportId, kept.ReusedFromVersion));
            Assert.Equal(["0"], await ScalarsAsync(up, "SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND NOT convalidated"));
            Assert.Equal(["fk_onsite_survey_report_survey_request | r"], await ScalarsAsync(up, """
                SELECT conname || ' | ' || confdeltype::text FROM pg_constraint WHERE conname = 'fk_onsite_survey_report_survey_request'
                """));
        }

        // The older purchase is completed by reuse: its report loses its appointment, so the previous schema cannot hold it and Down refuses.
        await using (var ctx = AfterSalesTestContext.CreateOn(database.NewContext()))
        {
            var technician = await ctx.Db.TechnicianAppointments.AsNoTracking().Where(a => a.Id == appointmentId).Select(a => a.AssignedTechnicianUserId!.Value).SingleAsync();
            var reused = await ctx.Installation.OnSite().ConfirmReplacementCompatibilityAsync(technician, appointmentId,
                new SmartSolar.Modules.OnSiteSurveys.ReplacementCompatibilityInput([]), None);
            Assert.True(reused.Succeeded, reused.ErrorCode + " " + reused.Message);
        }
        await using (var down = database.NewContext())
        {
            var refused = await Record.ExceptionAsync(() => down.GetService<IMigrator>().MigrateAsync(Migration));
            Assert.Contains("replacement purchase surveys without an appointment", refused?.ToString());
            Assert.Equal(Reuse, (await down.Database.GetAppliedMigrationsAsync()).Last());
            Assert.Equal(1, await down.OnSiteSurveyReports.CountAsync(r => r.AppointmentId == null));
        }
    }

    private static async Task<List<string>> ScalarsAsync(Microsoft.EntityFrameworkCore.DbContext db, string sql)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync()) rows.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!);
        return rows;
    }
}
