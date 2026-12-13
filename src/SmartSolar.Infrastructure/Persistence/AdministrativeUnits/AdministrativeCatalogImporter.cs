using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AdministrativeUnits;
using SmartSolar.Modules.AdministrativeUnits.Import;

namespace SmartSolar.Infrastructure.Persistence.AdministrativeUnits;

/// <summary>Outcome of a catalog import run (dry run or apply). <see cref="AlreadyApplied"/>: the database already holds exactly this dataset (nothing to change).</summary>
public sealed record CatalogImportResult(
    CatalogValidationReport Report,
    CatalogDiff? Diff,
    IReadOnlyList<string> Refusals,
    bool Applied,
    bool AlreadyApplied)
{
    public bool Succeeded => Report.IsValid && Refusals.Count == 0;
}

/// <summary>
/// Controlled import of an official catalog dataset (driven by the <c>admin-catalog import</c> CLI; there is no HTTP endpoint and no
/// startup import). <see cref="RunAsync"/> validates the files (manifest checksums, headers, codes, counts), compares them with the database and,
/// only with apply = true, writes everything in ONE transaction: idempotent upserts of the province, communes and reference points; communes of
/// the province missing from the dataset are closed (valid_to = the dataset's effective date) — nothing is ever deleted. A dataset older than the
/// stored catalog is refused; re-applying the same files changes nothing. Current catalog only (2026-12-14): no legacy conversion map and no
/// import-history table (the CLI output is the run's record).
/// </summary>
public sealed class AdministrativeCatalogImporter(AppDbContext db, TimeProvider time)
{
    /// <param name="appliedBy">Operator name given on the command line; printed by the CLI only (no import-history table since 2026-12-14).</param>
    public async Task<CatalogImportResult> RunAsync(CatalogDatasetFiles files, bool apply, string? appliedBy, CancellationToken cancellationToken)
    {
        var report = CatalogDatasetValidator.Validate(files);
        if (!report.IsValid) return new CatalogImportResult(report, null, [], false, false);

        var manifest = report.Manifest!;
        var province = await db.AdministrativeProvinces.AsNoTracking().FirstOrDefaultAsync(p => p.Code == manifest.ProvinceCode, cancellationToken);
        var communes = await db.AdministrativeCommunes.AsNoTracking().Where(c => c.ProvinceCode == manifest.ProvinceCode).ToListAsync(cancellationToken);
        var diff = CatalogDiffPlanner.Compute(report, province, communes);

        var refusals = diff.Refusals.ToList();
        var incoming = report.Communes.Select(c => c.Code).ToList();
        var elsewhere = await db.AdministrativeCommunes.AsNoTracking()
            .Where(c => incoming.Contains(c.Code) && c.ProvinceCode != manifest.ProvinceCode).Select(c => c.Code).ToListAsync(cancellationToken);
        if (elsewhere.Count > 0)
            refusals.Add($"Commune codes already stored under another province: {string.Join(", ", elsewhere.Take(20))}.");

        var alreadyApplied = !diff.HasChanges;   // idempotent: the same files again change nothing
        if (refusals.Count > 0) return new CatalogImportResult(report, diff, refusals, false, alreadyApplied);
        if (!apply) return new CatalogImportResult(report, diff, [], false, alreadyApplied);

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(cancellationToken, async token =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await ApplyAsync(report, diff, token);
            await transaction.CommitAsync(token);
            db.ChangeTracker.Clear();
        });
        return new CatalogImportResult(report, diff, [], true, alreadyApplied);
    }

    private async Task ApplyAsync(CatalogValidationReport report, CatalogDiff diff, CancellationToken token)
    {
        var manifest = report.Manifest!;
        var effective = manifest.EffectiveFrom!.Value;
        var key = manifest.DatasetKey!;
        var now = time.GetUtcNow();

        var province = await db.AdministrativeProvinces.FirstOrDefaultAsync(p => p.Code == manifest.ProvinceCode, token);
        if (province is null)
        {
            db.AdministrativeProvinces.Add(new AdministrativeProvince
            {
                Code = manifest.ProvinceCode!, Name = manifest.ProvinceName!.Trim(), UnitType = manifest.ProvinceUnitType!, ValidFrom = effective,
                DatasetKey = key, CreatedAt = now,
            });
        }
        else if (diff.ProvinceChanges.Count > 0)
        {
            province.Name = manifest.ProvinceName!.Trim();
            province.UnitType = manifest.ProvinceUnitType!;
            province.ValidTo = null;
            province.DatasetKey = key;
        }
        await db.SaveChangesAsync(token);

        var stored = (await db.AdministrativeCommunes.Where(c => c.ProvinceCode == manifest.ProvinceCode).ToListAsync(token))
            .ToDictionary(c => c.Code, StringComparer.Ordinal);
        foreach (var row in report.Communes)
        {
            if (!stored.TryGetValue(row.Code, out var commune))
            {
                db.AdministrativeCommunes.Add(new AdministrativeCommune
                {
                    Code = row.Code, ProvinceCode = row.ProvinceCode, Name = row.Name, SearchName = VietnameseText.Normalize(row.Name), UnitType = row.UnitType,
                    ValidFrom = effective, DatasetKey = key,
                });
                continue;
            }
            if (commune.Name == row.Name && commune.UnitType == row.UnitType && commune.ValidTo is null) continue;
            commune.Name = row.Name;
            commune.SearchName = VietnameseText.Normalize(row.Name);
            commune.UnitType = row.UnitType;
            commune.ValidTo = null;
            commune.DatasetKey = key;
        }
        foreach (var code in diff.ClosedCommunes)
        {
            var commune = stored[code];
            commune.ValidTo = effective > commune.ValidFrom ? effective : commune.ValidFrom.AddDays(1);
            commune.DatasetKey = key;
        }
        await db.SaveChangesAsync(token);

        // Verified reference points (optional file); communes not listed keep what they have.
        if (report.ReferencePoints.Count > 0)
        {
            var pointCodes = report.ReferencePoints.Select(p => p.CommuneCode).ToList();
            var targets = await db.AdministrativeCommunes.Where(c => pointCodes.Contains(c.Code)).ToDictionaryAsync(c => c.Code, StringComparer.Ordinal, token);
            foreach (var point in report.ReferencePoints)
            {
                var commune = targets[point.CommuneCode];
                commune.ReferenceLatitude = point.Latitude;
                commune.ReferenceLongitude = point.Longitude;
                commune.ReferencePointSource = point.Source;
            }
            await db.SaveChangesAsync(token);
        }
    }
}
