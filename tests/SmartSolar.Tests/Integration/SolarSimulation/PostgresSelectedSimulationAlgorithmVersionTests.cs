using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SmartSolar.Modules.SolarSimulation.Constants;
using SmartSolar.Modules.SolarSimulation.CreateSimulation;
using SmartSolar.Modules.SolarSimulation.Installation;
using SmartSolar.Modules.SolarSimulation.SelectSimulation;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Integration.SolarSimulation;

/// <summary>
/// Regression for the 2026-12-18 HTTP 500 on simulation selection, on a disposable PostgreSQL database (SQLite never enforces varchar lengths):
/// the real create + select handlers store <see cref="AlgorithmVersions.Current"/> (40 characters) in <c>selected_simulation.algorithm_version</c>,
/// now varchar(64). Down of 20261218044225_SelectedSimulationAlgorithmVersionLength refuses (never truncates) while such a value exists, and
/// Down / Up round-trips the column without changing a stored value.
/// </summary>
public sealed class PostgresSelectedSimulationAlgorithmVersionTests
{
    private const string Migration = "20261218044225_SelectedSimulationAlgorithmVersionLength";
    private const string Previous = "20261214045751_ContractAndQuotationTermsUnboundedText";
    private const string PreHotfixVersion = "layout-v2+shading-v1";

    private static Task<int> ColumnLengthAsync(DbContext db)
        => db.Database.SqlQueryRaw<int>(
            "SELECT character_maximum_length AS \"Value\" FROM information_schema.columns WHERE table_name = 'selected_simulation' AND column_name = 'algorithm_version'")
            .SingleAsync();

    [PostgresFact]
    public async Task Selecting_a_simulation_stores_the_current_algorithm_version_and_Down_refuses_instead_of_truncating()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var ctx = PreSurveyTestContext.ForExisting(database.NewContext());
        await using var db = database.NewContext();
        Assert.Contains(Migration, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(PostgresTestDatabase.LatestMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(64, await ColumnLengthAsync(db));

        // The production path: create a simulation, then select it as its owner. Under varchar(30) this failed with 22001 (HTTP 500).
        var (user, draft) = await ctx.SeedDraftWithSurfaceAsync();
        var product = await ctx.SeedPanelProductAsync(sku: $"PNL-{Guid.NewGuid():N}"[..20]);
        var created = await ctx.CreateSimulationHandler().HandleAsync(
            new CreateSimulationCommand(user.Id, draft.Id, 1, product.Id, MountingTypes.Flush, null, null, new InstallationRequest(null, null, null, null, null), null),
            CancellationToken.None);
        Assert.Equal(CreateSimulationOutcome.Created, created.Outcome);
        var selected = await ctx.SelectSimulationAsync(user.Id, draft.Id, created.Simulation!.SimulationId);
        Assert.Equal(SelectSimulationResultOutcome.Selected, selected.Outcome);

        Assert.True(AlgorithmVersions.Current.Length > 30);
        var stored = await db.SelectedSimulations.AsNoTracking().SingleAsync(s => s.PreSurveyId == draft.Id);
        Assert.Equal(AlgorithmVersions.Current, stored.AlgorithmVersion);
        Assert.Equal(created.Simulation.SimulationId, (await db.PreSurveys.AsNoTracking().SingleAsync(p => p.Id == draft.Id)).SelectedSimulationId);

        // Down would narrow the column back to 30: refused while the longer version is stored; nothing changes.
        var refused = await Record.ExceptionAsync(() => db.GetService<IMigrator>().MigrateAsync(Previous));
        Assert.Contains("selected_simulation.algorithm_version holds values longer than 30 characters", refused?.ToString());
        await using (var after = database.NewContext())
        {
            // EF steps the newer migrations down first, each in its own transaction: the head is this migration after the refusal.
            Assert.Equal(Migration, (await after.Database.GetAppliedMigrationsAsync()).Last());
            Assert.Equal(64, await ColumnLengthAsync(after));
            Assert.Equal(AlgorithmVersions.Current, (await after.SelectedSimulations.AsNoTracking().SingleAsync(s => s.PreSurveyId == draft.Id)).AlgorithmVersion);
        }

        // A row written before the hotfix (short version): Down / Up round-trips the column and keeps the stored value.
        await db.SelectedSimulations.Where(s => s.PreSurveyId == draft.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.AlgorithmVersion, PreHotfixVersion));
        await using (var down = database.NewContext())
        {
            await down.GetService<IMigrator>().MigrateAsync(Previous);
            Assert.Equal(30, await ColumnLengthAsync(down));
            Assert.Equal(PreHotfixVersion, await down.Database.SqlQueryRaw<string>(
                $"SELECT algorithm_version AS \"Value\" FROM selected_simulation WHERE pre_survey_id = '{draft.Id}'").SingleAsync());
        }
        await using (var up = database.NewContext())
        {
            await up.Database.MigrateAsync();
            Assert.Empty(await up.Database.GetPendingMigrationsAsync());
            Assert.Equal(64, await ColumnLengthAsync(up));
            Assert.Equal(PreHotfixVersion, (await up.SelectedSimulations.AsNoTracking().SingleAsync(s => s.PreSurveyId == draft.Id)).AlgorithmVersion);
        }
    }
}
