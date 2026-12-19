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
/// PostgreSQL guarantees of the on-site replacement purchase (20261218075528_OnSiteReplacementPurchaseOrigin) on a disposable local database: racing
/// purchases of one device, consecutive survey appointments under the no-overlap exclusion, one open purchase per device across the off-site and on-site
/// origins, the origin check, the rolling-deploy trigger for the previous API (pickup-based inserts without the new columns), the backfill and the guarded
/// Down. Never a shared database. Data is SYNTHETIC.
/// </summary>
public sealed class PostgresOnSiteReplacementPurchaseTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Migration = "20261218075528_OnSiteReplacementPurchaseOrigin";
    private const string Previous = "20261218044225_SelectedSimulationAlgorithmVersionLength";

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
    public async Task Racing_purchases_of_one_device_open_exactly_one_and_a_second_device_gets_the_next_free_hour()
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

        // A second device during the same visit: its appointment is the technician's next free hour (the exclusion constraint is never hit).
        var second = await ctx.OnSite().StartAsync(tech, v.VisitId, v.Panels[1].Id, OnSiteReplacementPurchaseTests.Agreed(v, 1), None);
        Assert.True(second.Succeeded, second.ErrorCode + " " + second.Message);
        await using (var check = database.NewContext())
        {
            var appointments = await check.TechnicianAppointments.AsNoTracking().Where(a => a.ReservedTechnicianUserId == tech && a.SurveyRequestId != null
                && check.SurveyRequests.Any(s => s.Id == a.SurveyRequestId && s.Source == SurveyRequestSources.ReplacementPurchase)).OrderBy(a => a.StartsAt).ToListAsync();
            Assert.Equal(2, appointments.Count);
            Assert.Equal(appointments[0].EndsAt, appointments[1].StartsAt);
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
        var started = await ctx.Pickups().StartReplacementPurchaseAsync(o.H.TechnicianId, visit, item, None);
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
            purchaseId = (await ctx.Pickups().StartReplacementPurchaseAsync(o.H.TechnicianId, visit, item, None)).Value!.SurveyRequestId;
            var pickup = await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync(i => i.Id == item);
            (assetId, serviceItemId, requestId) = (pickup.AssetId, pickup.ServiceItemId, o.RequestId);
        }

        // The data a deployment of the previous version held (no origin device / item columns), then this migration: the existing purchase is backfilled.
        await database.RewindToSchemaAsync(Previous);
        await using (var up = database.NewContext())
        {
            await up.Database.MigrateAsync();
            Assert.Equal(Migration, (await up.Database.GetAppliedMigrationsAsync()).Last());
            var backfilled = await up.SurveyRequests.AsNoTracking().SingleAsync(s => s.Id == purchaseId);
            Assert.Equal(((Guid?)assetId, (Guid?)serviceItemId), (backfilled.OriginAssetId, backfilled.OriginServiceItemId));

            // An on-site purchase (no pickup) cannot be represented by the previous schema: Down refuses and nothing changes.
            await up.SurveyRequests.Where(s => s.Id == purchaseId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SurveyRequestStatus.Cancelled));
            up.SurveyRequests.Add(Purchase(backfilled, requestId, assetId, null, serviceItemId));
            await up.SaveChangesAsync();
        }
        await using (var down = database.NewContext())
        {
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
    public async Task The_survey_shortcut_satisfies_the_report_and_quotation_constraints_and_frees_the_rest_of_the_hour()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var v = await OnSiteReplacementPurchaseTests.MaintenanceVisitAsync(ctx, damaged: 2);
        var tech = v.H.TechnicianId;
        for (var i = 0; i < 2; i++) Assert.True((await ctx.OnSite().RecordDamageAsync(tech, v.VisitId, OnSiteReplacementPurchaseTests.Damage(v, i), None)).Succeeded);
        var first = (await ctx.OnSite().StartAsync(tech, v.VisitId, v.Panels[0].Id, OnSiteReplacementPurchaseTests.Agreed(v), None)).Value!;
        var firstSlot = await ctx.Db.TechnicianAppointments.AsNoTracking().SingleAsync(a => a.Id == first.AppointmentId);
        ctx.Clock.Now = firstSlot.StartsAt.AddMinutes(10).ToUniversalTime();
        var photo = await ctx.Installation.VerifiedFileAsync(tech, SmartSolar.Modules.Files.FilePurposes.OnSiteSurveyEvidence);

        // ck_onsite_survey_report_completed and the report → appointment composite key accept the purchase's own completed report.
        var confirmed = await ctx.Installation.OnSite().ConfirmReplacementCompatibilityAsync(tech, first.AppointmentId, ReplacementPurchaseSurveyShortcutTests.Compatible(photo), None);
        Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);

        // The quotation → report composite key (same survey request) accepts the cart built on it.
        var catalog = await AutomaticQuotationFixture.SeedCatalogAsync(ctx.Installation);
        var quotations = ctx.Installation.Quotations();
        var cart = (await quotations.CreateCartAsync(tech, first.SurveyRequestId, "Replacement panel", None)).Value!;
        cart = (await quotations.AddCartLineAsync(tech, cart.QuotationId, cart.Revision, catalog.Panel.Id, 1m, None)).Value!;
        var issued = await quotations.IssueCartAsync(tech, cart.QuotationId, cart.Revision, None);
        Assert.True(issued.Succeeded, issued.ErrorCode + " " + issued.Message);

        // The next purchase of the visit starts now, inside the first purchase's hour: the no-overlap exclusion counts a completed appointment only until it completed.
        var second = await ctx.OnSite().StartAsync(tech, v.VisitId, v.Panels[1].Id, OnSiteReplacementPurchaseTests.Agreed(v, 1), None);
        Assert.True(second.Succeeded, second.ErrorCode + " " + second.Message);
        await using var check = database.NewContext();
        var report = await check.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == first.SurveyRequestId);
        Assert.Equal((first.AppointmentId, 1), (report.AppointmentId, report.Version));
        Assert.Equal(report.Id, (await check.Quotations.AsNoTracking().SingleAsync(q => q.Id == cart.QuotationId)).OnSiteSurveyReportId);
        var secondSlot = await check.TechnicianAppointments.AsNoTracking().SingleAsync(a => a.Id == second.Value!.AppointmentId);
        Assert.True(secondSlot.StartsAt < firstSlot.EndsAt);
    }
}
