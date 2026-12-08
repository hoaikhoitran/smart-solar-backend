using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;

namespace SmartSolar.Tests.Integration.Persistence;

/// <summary>
/// Executes the owner-approved historical warranty scripts (guides/database-architecture-audit/22a preflight, 22b backfill) unchanged on a disposable
/// local PostgreSQL database migrated with every migration. Never a shared or production database. Proves: the start is the persisted CUSTOMER acceptance
/// (identical to what the application computes today), a staff acceptance is not evidence, an unknown duration stays unknown, existing dates are kept,
/// historical replacements continue the original's warranty, and a second run changes nothing.
/// </summary>
public sealed class PostgresHistoricalWarrantyBackfillTests
{
    private static string Script(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SmartSolar.sln"))) directory = directory.Parent;
        return File.ReadAllText(Path.Combine(directory!.FullName, "guides", "database-architecture-audit", name));
    }

    private static async Task ExecuteAsync(PostgresTestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<Dictionary<string, long>> PreflightAsync(PostgresTestDatabase database)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(Script("22a_historical_warranty_preflight_readonly.sql"), connection);
        await using var reader = await command.ExecuteReaderAsync();
        do
        {
            if (reader.FieldCount == 6 && await reader.ReadAsync())
                return Enumerable.Range(0, 6).ToDictionary(reader.GetName, i => reader.GetInt64(i));
        } while (await reader.NextResultAsync());
        throw new InvalidOperationException("The preflight returned no count row.");
    }

    private static async Task<Dictionary<Guid, (int? Months, string? Source, DateTimeOffset? Starts, DateTimeOffset? Ends)>> WarrantiesAsync(PostgresTestDatabase database, Guid projectId)
    {
        await using var db = database.NewContext();
        return await db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == projectId)
            .ToDictionaryAsync(a => a.Id, a => (a.WarrantyMonths, a.WarrantySource, a.WarrantyStartsAt, a.WarrantyEndsAt));
    }

    [PostgresFact]
    public async Task The_backfill_dates_historical_assets_from_the_customer_acceptance_only_keeps_unknowns_and_existing_dates_and_is_idempotent()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var (h, lot) = await LotReplacementTests.HandedOverWithLotAsync(ctx);
        var fault = await ctx.FaultAsync(h, "Panel string offline", lot);
        await using (var db = database.NewContext())
        {
            var acceptedAt = (await db.InstallationAcceptances.AsNoTracking().SingleAsync(x => x.ProjectId == h.ProjectId && x.DecidedAt != null)).DecidedAt!.Value;
            var original = await db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == lot);
            // What the application itself computed at acceptance: the backfill must reproduce it exactly.
            Assert.Equal(acceptedAt, original.WarrantyStartsAt);
            Assert.Equal(144, original.WarrantyMonths);
        }
        var expected = (await WarrantiesAsync(database, h.ProjectId))[lot];

        // Historical shapes: (1) the lot without dates, (2) an asset already dated differently (must be kept), (3) an own asset with an unknown
        // duration, (4) an after-sales replacement of the lot without any warranty facts, (5) an asset whose duration is unverified legacy data.
        Guid unknown = Guid.NewGuid(), replacement = Guid.NewGuid(), legacy = Guid.NewGuid();
        await using (var db = database.NewContext())
        {
            var template = await db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == lot);
            InstalledAsset Copy(Guid id, string type, int quantity, int? months, string? source, Guid? requestId, Guid? replaces) => new()
            {
                Id = id, ProjectId = template.ProjectId, AssetType = type, ProductId = template.ProductId, Manufacturer = template.Manufacturer,
                Model = template.Model, Quantity = quantity, WarrantyMonths = months, WarrantySource = source, RegisteredByUserId = template.RegisteredByUserId,
                RegisteredAt = template.RegisteredAt, ServiceRequestId = requestId, ReplacesAssetId = replaces,
            };
            db.InstalledAssets.AddRange(
                Copy(unknown, "OTHER", 3, null, null, null, null),
                Copy(legacy, "OTHER", 2, 120, "LEGACY_UNVERIFIED", null, null),
                Copy(replacement, AssetTypes.Panel, 1, null, null, fault.RequestId, lot));
            await db.SaveChangesAsync();
        }
        await ExecuteAsync(database, $"""
            UPDATE installed_asset SET warranty_starts_at = NULL, warranty_ends_at = NULL WHERE id = '{lot}';
            UPDATE installed_asset SET warranty_months = 60, warranty_source = 'CATALOG_PRODUCT',
                   warranty_starts_at = '2020-01-01T00:00:00Z', warranty_ends_at = '2025-01-01T00:00:00Z'
             WHERE project_id = '{h.ProjectId}' AND asset_type = 'INVERTER' AND service_request_id IS NULL;
            """);
        var inverter = (await WarrantiesAsync(database, h.ProjectId)).Single(kv => kv.Value.Months == 60).Key;
        var before = await WarrantiesAsync(database, h.ProjectId);

        // A staff (internal) acceptance is not evidence: nothing is dated, nothing else changes.
        await ExecuteAsync(database, $"UPDATE installation_acceptance SET decided_by_role = 'MANAGER' WHERE project_id = '{h.ProjectId}' AND decision = 'ACCEPTED'");
        var staffOnly = await PreflightAsync(database);
        Assert.Equal(0, staffOnly["would_be_dated"]);
        Assert.Equal(1, staffOnly["unresolved_no_customer_acceptance_evidence"]);
        await ExecuteAsync(database, Script("22b_historical_warranty_backfill.sql"));
        Assert.Equal(before, await WarrantiesAsync(database, h.ProjectId));

        // With the customer's own acceptance the preflight counts exactly the lot, and the backfill dates it like the application does.
        await ExecuteAsync(database, $"UPDATE installation_acceptance SET decided_by_role = 'CUSTOMER' WHERE project_id = '{h.ProjectId}' AND decision = 'ACCEPTED'");
        var preflight = await PreflightAsync(database);
        Assert.Equal(1, preflight["would_be_dated"]);
        Assert.Equal(1, preflight["projects_would_be_dated"]);
        Assert.Equal(1, preflight["replacements_without_warranty"]);
        Assert.Equal(2, preflight["unresolved_unknown_or_unverified_duration"]);   // the unknown and the LEGACY_UNVERIFIED asset
        await ExecuteAsync(database, Script("22b_historical_warranty_backfill.sql"));
        var after = await WarrantiesAsync(database, h.ProjectId);

        Assert.Equal(expected, after[lot]);                                       // acceptance time + 144 months, Asia/Ho_Chi_Minh calendar
        Assert.Equal(before[inverter], after[inverter]);                          // an existing confirmed date is never changed
        Assert.Equal(((int?)null, (string?)null, (DateTimeOffset?)null, (DateTimeOffset?)null), after[unknown]);
        Assert.Equal((120, "LEGACY_UNVERIFIED", (DateTimeOffset?)null, (DateTimeOffset?)null), after[legacy]);
        Assert.Equal(expected, after[replacement]);                               // the replacement keeps the original's coverage and expiry
        Assert.Equal(0, (await PreflightAsync(database))["would_be_dated"]);

        // Idempotent: a second run changes nothing.
        await ExecuteAsync(database, Script("22b_historical_warranty_backfill.sql"));
        Assert.Equal(after, await WarrantiesAsync(database, h.ProjectId));
    }
}
