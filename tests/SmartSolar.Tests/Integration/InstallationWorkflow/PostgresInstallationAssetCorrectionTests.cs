using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.Unit.InstallationWorkflow.InstallationLotRegistrationTests;
using static SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests;

namespace SmartSolar.Tests.Integration.InstallationWorkflow;

/// <summary>
/// Installation asset correction and removal on a real PostgreSQL (every migration applied): concurrent callers on their own connections are serialised
/// by the technician-profile lock and the project revision token, so exactly one conflicting mutation commits; an approval is never left describing
/// equipment that changed; a failing audit insert rolls the whole correction back. Data is SYNTHETIC.
/// </summary>
public sealed class PostgresInstallationAssetCorrectionTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed record World(PostgresTestDatabase Database, InstallationWorkflowTestContext Ctx, Paid Paid, Guid ProjectId, Guid Tech,
        SmartSolar.Modules.Catalog.Entities.Product Panel, SmartSolar.Modules.Catalog.Entities.Product Inverter) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Ctx.DisposeAsync();
            await Database.DisposeAsync();
        }

        public async Task<int> RevisionAsync()
        {
            await using var db = Database.NewContext();
            return (await db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == ProjectId)).Revision;
        }
    }

    private static async Task<World> StartedAsync(params Func<World, AssetInput>[] assets)
    {
        var (database, ctx) = await PostgresRace.WorldAsync();
        var (paid, project, tech, _) = await ScheduledAsync(ctx);
        await StartAsync(ctx, project.ProjectId, tech);
        await AddCompletionEvidenceAsync(ctx, project.ProjectId, tech);
        var (panel, inverter) = await ContractedAsync(ctx, project.ContractId);
        var world = new World(database, ctx, paid, project.ProjectId, tech, panel, inverter);
        if (assets.Length > 0)
            Assert.True((await ctx.Installations().RegisterAssetsAsync(tech, project.ProjectId, assets.Select(a => a(world)).ToList(), None)).Succeeded);
        return world;
    }

    private static async Task<Guid> LotAsync(World w, int quantity)
    {
        await using var db = w.Database.NewContext();
        return (await db.InstalledAssets.AsNoTracking().SingleAsync(a => a.ProjectId == w.ProjectId && a.AssetType == "PANEL" && a.Quantity == quantity && a.SerialNumber == null)).Id;
    }

    private static async Task<int> EventsAsync(World w, string type)
    {
        await using var db = w.Database.NewContext();
        return await db.InstallationEvents.CountAsync(e => e.ProjectId == w.ProjectId && e.EventType == type);
    }

    [PostgresFact]
    public async Task Two_corrections_with_the_same_revision_commit_exactly_one()
    {
        await using var w = await StartedAsync(x => Lot(x.Panel, "PANEL", 15), x => Serialised(x.Inverter, "INVERTER", "PGC-INV-1"));
        var lot = await LotAsync(w, 15);
        var revision = await w.RevisionAsync();

        var results = await PostgresRace.RaceAsync(w.Database, 2, (db, i) => w.Ctx.Installations(db).UpdateAssetAsync(w.Tech, w.ProjectId, lot,
            new AssetCorrectionInput(revision, Lot(w.Panel, "PANEL", i == 0 ? 12 : 11), $"client {i}"), None));

        var winner = Assert.Single(results, r => r.Succeeded);
        Assert.Equal(InstallationErrorCodes.StaleRevision, Assert.Single(results, r => !r.Succeeded).ErrorCode);
        await using var db = w.Database.NewContext();
        var stored = await db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == lot);
        Assert.Equal(winner.Value!.Assets.Single(a => a.AssetId == lot).Quantity, stored.Quantity);
        Assert.Equal(revision + 1, await w.RevisionAsync());
        Assert.Equal(1, await EventsAsync(w, InstallationEventTypes.AssetCorrected));
    }

    [PostgresFact]
    public async Task A_correction_racing_a_removal_of_the_same_asset_leaves_one_consistent_outcome()
    {
        await using var w = await StartedAsync(x => Lot(x.Panel, "PANEL", 12), x => Lot(x.Panel, "PANEL", 3), x => Serialised(x.Inverter, "INVERTER", "PGC-INV-2"));
        var extra = await LotAsync(w, 3);
        var revision = await w.RevisionAsync();

        var results = await PostgresRace.RaceAsync(w.Database, 2, (db, i) => i == 0
            ? w.Ctx.Installations(db).UpdateAssetAsync(w.Tech, w.ProjectId, extra, new AssetCorrectionInput(revision, Lot(w.Panel, "PANEL", 2), "recount"), None)
            : w.Ctx.Installations(db).RemoveAssetAsync(w.Tech, w.ProjectId, extra, revision, "duplicate lot", None));

        Assert.Single(results, r => r.Succeeded);
        Assert.Equal(InstallationErrorCodes.StaleRevision, Assert.Single(results, r => !r.Succeeded).ErrorCode);
        await using var db = w.Database.NewContext();
        var row = await db.InstalledAssets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == extra);
        var corrected = await EventsAsync(w, InstallationEventTypes.AssetCorrected);
        var removed = await EventsAsync(w, InstallationEventTypes.AssetRemoved);
        if (results[0].Succeeded) Assert.Equal((2, 1, 0), (row!.Quantity, corrected, removed));
        else Assert.Equal(((InstalledAsset?)null, 0, 1), (row, corrected, removed));
        Assert.Equal(revision + 1, await w.RevisionAsync());
    }

    [PostgresFact]
    public async Task A_removal_racing_the_completion_report_never_changes_equipment_under_a_submitted_report()
    {
        await using var w = await StartedAsync(x => Lot(x.Panel, "PANEL", 12), x => Lot(x.Panel, "PANEL", 3), x => Serialised(x.Inverter, "INVERTER", "PGC-INV-3"));
        Assert.True((await w.Ctx.Installations().ApproveSubstitutionAsync(w.Paid.ManagerId, w.ProjectId, await w.RevisionAsync(), "Customer wanted 3 more", None)).Succeeded);
        var extra = await LotAsync(w, 3);
        var revision = await w.RevisionAsync();

        var results = await PostgresRace.RaceAsync(w.Database, 2, (db, i) => i == 0
            ? w.Ctx.Installations(db).RemoveAssetAsync(w.Tech, w.ProjectId, extra, revision, "not installed after all", None)
            : w.Ctx.Installations(db).ReportCompletionAsync(w.Tech, w.ProjectId, "15 panels installed", revision, None));

        Assert.Single(results, r => r.Succeeded);
        Assert.Equal(InstallationErrorCodes.StaleRevision, Assert.Single(results, r => !r.Succeeded).ErrorCode);
        await using var db = w.Database.NewContext();
        var project = await db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == w.ProjectId);
        var lotExists = await db.InstalledAssets.AnyAsync(a => a.Id == extra);
        var approval = await db.EquipmentSubstitutions.AsNoTracking().SingleAsync(s => s.ProjectId == w.ProjectId);
        if (results[1].Succeeded)
            Assert.Equal((InstallationStatuses.PendingCustomerAcceptance, true, EquipmentSubstitutionStatuses.InternallyApproved), (project.Status, lotExists, approval.Status));
        else
            Assert.Equal((InstallationStatuses.InProgress, false, EquipmentSubstitutionStatuses.Superseded), (project.Status, lotExists, approval.Status));
    }

    [PostgresFact]
    public async Task An_approval_racing_a_correction_is_never_left_on_a_stale_comparison()
    {
        await using var w = await StartedAsync(x => Lot(x.Panel, "PANEL", 11), x => Serialised(x.Inverter, "INVERTER", "PGC-INV-4"));
        var lot = await LotAsync(w, 11);
        var revision = await w.RevisionAsync();

        var results = await PostgresRace.RaceAsync(w.Database, 2, async (db, i) => i == 0
            ? (await w.Ctx.Installations(db).ApproveSubstitutionAsync(w.Paid.ManagerId, w.ProjectId, revision, "Short one panel", None)).ErrorCode
            : (await w.Ctx.Installations(db).UpdateAssetAsync(w.Tech, w.ProjectId, lot, new AssetCorrectionInput(revision, Lot(w.Panel, "PANEL", 12), "found the 12th"), None)).ErrorCode);

        Assert.Single(results, code => code is null);
        Assert.Single(results, code => code == InstallationErrorCodes.StaleRevision);
        // Whatever won, an active approval (if any) describes exactly the current equipment.
        var view = (await w.Ctx.Installations(w.Database.NewContext()).GetForManagerAsync(w.ProjectId, None)).Value!;
        await using var db = w.Database.NewContext();
        var active = await db.EquipmentSubstitutions.AsNoTracking().Where(s => s.ProjectId == w.ProjectId && s.Status == EquipmentSubstitutionStatuses.InternallyApproved).ToListAsync();
        if (results[0] is null)
        {
            Assert.Equal(view.Equipment!.Fingerprint, Assert.Single(active).Fingerprint);
            Assert.Equal(EquipmentComparisonStatuses.Approved, view.Equipment.Status);
        }
        else
        {
            Assert.Empty(active);
            Assert.Equal(EquipmentComparisonStatuses.Matches, view.Equipment!.Status);
        }
    }

    [PostgresFact]
    public async Task Registration_retries_duplicate_serials_are_refused_but_a_retried_lot_is_kept_and_removable()
    {
        await using var w = await StartedAsync();
        // The same serialised device sent twice at once (a client retry): exactly one row.
        var serialRace = await PostgresRace.RaceAsync(w.Database, 2, (db, _) =>
            w.Ctx.Installations(db).RegisterAssetsAsync(w.Tech, w.ProjectId, [Serialised(w.Inverter, "INVERTER", "PGC-RETRY-INV")], None));
        Assert.Single(serialRace, r => r.Succeeded);
        Assert.Contains(Assert.Single(serialRace, r => !r.Succeeded).ErrorCode, new[] { InstallationErrorCodes.DuplicateSerial, InstallationErrorCodes.StaleRevision });
        await using (var db = w.Database.NewContext())
            Assert.Equal(1, await db.InstalledAssets.CountAsync(a => a.ProjectId == w.ProjectId && a.SerialNumber == "PGC-RETRY-INV"));

        // A lot has no natural key and POST /assets has no idempotency key (unchanged contract): a retried lot is a second lot. The comparison shows
        // the excess and the removal endpoint corrects it.
        var lotRace = await PostgresRace.RaceAsync(w.Database, 2, (db, _) =>
            w.Ctx.Installations(db).RegisterAssetsAsync(w.Tech, w.ProjectId, [Lot(w.Panel, "PANEL", 12)], None));
        Assert.All(lotRace, r => Assert.True(r.Succeeded, r.Message));
        var view = (await w.Ctx.Installations(w.Database.NewContext()).GetForTechnicianAsync(w.Tech, w.ProjectId, None)).Value!;
        Assert.Equal(EquipmentComparisonStatuses.ApprovalRequired, view.Equipment!.Status);
        var duplicate = view.Assets.Where(a => a.AssetType == "PANEL").OrderBy(a => a.AssetId).First().AssetId;
        var removed = await w.Ctx.Installations(w.Database.NewContext()).RemoveAssetAsync(w.Tech, w.ProjectId, duplicate, view.Revision, "client retried the registration", None);
        Assert.True(removed.Succeeded, removed.Message);
        Assert.Equal(EquipmentComparisonStatuses.Matches, removed.Value!.Equipment!.Status);
    }

    [PostgresFact]
    public async Task A_failing_audit_insert_rolls_back_the_asset_the_approval_and_the_revision()
    {
        await using var w = await StartedAsync(x => Lot(x.Panel, "PANEL", 11), x => Serialised(x.Inverter, "INVERTER", "PGC-INV-6"));
        Assert.True((await w.Ctx.Installations().ApproveSubstitutionAsync(w.Paid.ManagerId, w.ProjectId, await w.RevisionAsync(), "Short one panel", None)).Succeeded);
        var lot = await LotAsync(w, 11);
        var revision = await w.RevisionAsync();
        await using (var db = w.Database.NewContext())
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION test_fail_asset_audit() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF NEW.event_type IN ('ASSET_CORRECTED', 'ASSET_REMOVED') THEN RAISE EXCEPTION 'simulated audit failure'; END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER test_fail_asset_audit BEFORE INSERT ON installation_event FOR EACH ROW EXECUTE FUNCTION test_fail_asset_audit();
                """);
        }

        await Assert.ThrowsAnyAsync<Exception>(() => w.Ctx.Installations(w.Database.NewContext()).UpdateAssetAsync(w.Tech, w.ProjectId, lot,
            new AssetCorrectionInput(revision, Lot(w.Panel, "PANEL", 12), "found the 12th"), None));
        await Assert.ThrowsAnyAsync<Exception>(() => w.Ctx.Installations(w.Database.NewContext()).RemoveAssetAsync(w.Tech, w.ProjectId, lot, revision, "gone", None));

        await using var check = w.Database.NewContext();
        Assert.Equal(11, (await check.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == lot)).Quantity);
        Assert.Equal(revision, await w.RevisionAsync());
        Assert.Equal(EquipmentSubstitutionStatuses.InternallyApproved, (await check.EquipmentSubstitutions.AsNoTracking().SingleAsync(s => s.ProjectId == w.ProjectId)).Status);
        Assert.Equal(0, await EventsAsync(w, InstallationEventTypes.AssetCorrected) + await EventsAsync(w, InstallationEventTypes.AssetRemoved));
    }
}
