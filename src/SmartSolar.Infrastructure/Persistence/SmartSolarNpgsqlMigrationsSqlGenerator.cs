#pragma warning disable EF1001 // INpgsqlSingletonOptions is a provider-internal constructor dependency of NpgsqlMigrationsSqlGenerator.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.Internal;
using Npgsql.EntityFrameworkCore.PostgreSQL.Migrations;

namespace SmartSolar.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL migrations SQL generator that never creates or drops a foreign key the target model marks
/// <see cref="ForeignKeyNormalizationCatalog.NoDatabaseConstraint"/> (EnsureCreated, create scripts, operations of future model diffs).
/// Historical migrations are unaffected: their target models (Designer files) do not carry the annotation, so they still create those FKs and
/// migration <c>RedundantForeignKeyReduction</c> drops them. Registered for Npgsql contexts only (<see cref="AppDbContext"/>.OnConfiguring);
/// SQLite test schemas keep every FK.
/// </summary>
public sealed class SmartSolarNpgsqlMigrationsSqlGenerator(MigrationsSqlGeneratorDependencies dependencies, INpgsqlSingletonOptions npgsqlOptions)
    : NpgsqlMigrationsSqlGenerator(dependencies, npgsqlOptions)
{
    protected override void Generate(AddForeignKeyOperation operation, IModel? model, MigrationCommandListBuilder builder, bool terminate = true)
    {
        if (HasNoDatabaseConstraint(model, operation.Table, operation.Schema, operation.Name)) return;
        base.Generate(operation, model, builder, terminate);
    }

    protected override void Generate(DropForeignKeyOperation operation, IModel? model, MigrationCommandListBuilder builder, bool terminate = true)
    {
        if (HasNoDatabaseConstraint(model, operation.Table, operation.Schema, operation.Name)) return;
        base.Generate(operation, model, builder, terminate);
    }

    protected override void CreateTableForeignKeys(CreateTableOperation operation, IModel? model, MigrationCommandListBuilder builder)
    {
        if (!operation.ForeignKeys.Any(fk => HasNoDatabaseConstraint(model, operation.Name, operation.Schema, fk.Name)))
        {
            base.CreateTableForeignKeys(operation, model, builder);
            return;
        }
        var all = operation.ForeignKeys.ToList();
        operation.ForeignKeys.RemoveAll(fk => HasNoDatabaseConstraint(model, operation.Name, operation.Schema, fk.Name));
        try { base.CreateTableForeignKeys(operation, model, builder); }
        finally { operation.ForeignKeys.Clear(); operation.ForeignKeys.AddRange(all); }
    }

    /// <summary>True when the model maps a constraint of that name on that table to an FK marked <see cref="ForeignKeyNormalizationCatalog.NoDatabaseConstraint"/>.</summary>
    internal static bool HasNoDatabaseConstraint(IModel? model, string table, string? schema, string name)
        => model?.GetRelationalModel().FindTable(table, schema)?.ForeignKeyConstraints
            .Any(c => c.Name == name && c.MappedForeignKeys.Any(fk => fk.FindAnnotation(ForeignKeyNormalizationCatalog.NoDatabaseConstraint) is not null)) == true;
}
