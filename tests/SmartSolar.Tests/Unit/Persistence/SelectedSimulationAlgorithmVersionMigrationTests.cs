using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using SmartSolar.Infrastructure.Persistence;
using SmartSolar.Infrastructure.Persistence.Migrations;
using SmartSolar.Modules.SolarSimulation.Constants;
using SmartSolar.Modules.SolarSimulation.Entities;

namespace SmartSolar.Tests.Unit.Persistence;

/// <summary>
/// Regression for the 2026-12-18 HTTP 500 on simulation selection: <see cref="AlgorithmVersions.Current"/> (40 characters) did not fit
/// <c>selected_simulation.algorithm_version</c> varchar(30), and SQLite-backed tests never enforce varchar lengths. These checks need no database:
/// the PostgreSQL model, the migration snapshot and the 20261218044225_SelectedSimulationAlgorithmVersionLength migration must all agree on a
/// column wide enough for every version string the application persists.
/// </summary>
public sealed class SelectedSimulationAlgorithmVersionMigrationTests
{
    private const int ExpectedLength = 64;

    private static AppDbContext ModelOnly() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost;Database=model_only").Options);

    private static SelectedSimulationAlgorithmVersionLength Migration()
    {
        using var db = ModelOnly();
        return new SelectedSimulationAlgorithmVersionLength { ActiveProvider = db.Database.ProviderName! };
    }

    [Fact]
    public void The_persisted_algorithm_version_fits_the_PostgreSQL_column()
    {
        using var db = ModelOnly();
        var property = db.Model.FindEntityType(typeof(SelectedSimulation))!.FindProperty(nameof(SelectedSimulation.AlgorithmVersion))!;

        Assert.Equal("algorithm_version", property.GetColumnName());
        Assert.Equal(ExpectedLength, property.GetMaxLength());
        Assert.Equal("character varying(64)", property.GetColumnType());
        // The value the selection handler writes (and that broke selection under varchar(30)) must fit.
        Assert.True(AlgorithmVersions.Current.Length > 30, "the regression case: the current version is longer than the former limit");
        Assert.True(AlgorithmVersions.Current.Length <= property.GetMaxLength(),
            $"AlgorithmVersions.Current ({AlgorithmVersions.Current.Length} chars) exceeds selected_simulation.algorithm_version ({property.GetMaxLength()})");
    }

    [Fact]
    public void The_migration_snapshot_matches_the_model()
    {
        using var db = ModelOnly();
        IModel snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        var entity = snapshot.GetEntityTypes().Single(e => e.GetTableName() == "selected_simulation");
        var property = entity.FindProperty(nameof(SelectedSimulation.AlgorithmVersion))!;

        Assert.Equal(ExpectedLength, property.GetMaxLength());
        Assert.Equal("character varying(64)", property.GetColumnType());
    }

    [Fact]
    public void Up_only_widens_the_algorithm_version_column()
    {
        var altered = Assert.Single(Migration().UpOperations);
        var column = Assert.IsType<AlterColumnOperation>(altered);

        Assert.Equal(("selected_simulation", "algorithm_version"), (column.Table, column.Name));
        Assert.Equal(("character varying(64)", ExpectedLength, false), (column.ColumnType, column.MaxLength, column.IsNullable));
        Assert.Equal(("character varying(30)", 30, false), (column.OldColumn.ColumnType, column.OldColumn.MaxLength, column.OldColumn.IsNullable));
    }

    [Fact]
    public void Down_refuses_to_truncate_before_narrowing_the_column()
    {
        var down = Migration().DownOperations;

        Assert.Equal(2, down.Count);
        var guard = Assert.IsType<SqlOperation>(down[0]);
        Assert.Contains("char_length(algorithm_version) > 30", guard.Sql);
        Assert.Contains("RAISE EXCEPTION", guard.Sql);
        var column = Assert.IsType<AlterColumnOperation>(down[1]);
        Assert.Equal(("selected_simulation", "algorithm_version", "character varying(30)"), (column.Table, column.Name, column.ColumnType));
    }
}
