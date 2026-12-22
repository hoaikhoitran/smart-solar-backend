using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;
using static SmartSolar.Tests.TestSupport.PostgresRace;
using static SmartSolar.Tests.Unit.AfterSales.ReplacementCompletionTests;

namespace SmartSolar.Tests.Integration.Persistence;

/// <summary>
/// PostgreSQL guarantees of the warranty replacement completion rule (2026-12-22, production BD003) on a disposable local database: the refusal of a
/// replacement item reported done without a device changes nothing, the serial check is case-insensitive on PostgreSQL (the installation stores
/// upper-cased serials, the catalog brand is mixed-case), and racing identical reports register exactly one replacement. Never a shared database. Data is
/// SYNTHETIC.
/// </summary>
public sealed class PostgresReplacementCompletionTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [PostgresFact]
    public async Task A_replacement_item_without_a_device_is_refused_atomically_and_a_registered_serial_is_refused_in_any_case()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var v = await WarrantyReplacementAsync(ctx);
        var before = await StateAsync(ctx, v);

        var refused = await ctx.Technician().ReportWorkAsync(v.H.TechnicianId, v.VisitId, "hoàn thành", Results(v, v.DamageItems[0]), [], null, None);

        Assert.Equal(AfterSalesErrorCodes.ReplacementDeviceRequired, refused.ErrorCode);
        Assert.Equal(before, await StateAsync(ctx, v));
        var taken = (await ctx.Db.InstalledAssets.AsNoTracking()
            .FirstAsync(a => a.ProjectId == v.Panels[0].ProjectId && a.AssetType == AssetTypes.Panel && a.Id != v.Panels[0].Id && a.SerialNumber != null)).SerialNumber!;
        foreach (var serial in new[] { taken, taken.ToLowerInvariant() })
            Assert.Equal(AfterSalesErrorCodes.DuplicateSerial, (await ctx.Technician().ReportWorkAsync(v.H.TechnicianId, v.VisitId, "hoàn thành",
                Results(v, v.DamageItems[0]), [Swap(v, 0, serial)], null, None)).ErrorCode);
        Assert.Equal(before, await StateAsync(ctx, v));
        Assert.Equal(0, await ctx.Db.InstalledAssets.CountAsync(a => a.ServiceRequestId == v.RequestId));
    }

    [PostgresFact]
    public async Task Racing_identical_reports_with_the_device_complete_once_and_register_exactly_one_replacement()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        await using var _ = database;
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var v = await WarrantyReplacementAsync(ctx);

        var results = await RaceAsync(database, 3, (db, i) => ctx.Technician(db).ReportWorkAsync(v.H.TechnicianId, v.VisitId, "hoàn thành",
            Results(v, v.DamageItems[0]), [Swap(v, 0, "PG-PNL-RACE-1")], null, None));

        Assert.Single(results, r => r.Succeeded);
        var state = await StateAsync(ctx, v);
        Assert.Equal((ServiceRequestStatuses.PendingCustomerAcceptance, ItemStatuses.Done, VisitStatuses.Reported, 1),
            (state.RequestStatus, state.ItemStatus, state.VisitStatus, state.Replacements));
        Assert.Equal(InstalledAssetStatuses.PendingAcceptance,
            (await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.ReplacesAssetId == v.Panels[0].Id)).Status);
    }
}
