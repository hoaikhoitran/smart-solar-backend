using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartSolar.Modules.SolarSimulation.Energy;
using SmartSolar.Modules.SolarSimulation.Entities;

namespace SmartSolar.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL store of valid PVGIS datasets (payload gzip-compressed). Singleton: every call uses its own scope and context, so a shared
/// computation that outlives the request which started it never touches a disposed context.
/// </summary>
public sealed class PvgisDatasetSnapshotStore(IServiceScopeFactory scopes) : IPvgisDatasetStore
{
    public async Task<PvgisDataset?> FindAsync(string cacheKey, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Set<PvgisDatasetSnapshot>().AsNoTracking().FirstOrDefaultAsync(x => x.CacheKey == cacheKey, cancellationToken);
        return row is null ? null : new PvgisDataset(row.CacheKey, row.Kind, Decompress(row.Payload), row.PayloadSha256, row.StoredAt);
    }

    public async Task SaveAsync(PvgisDataset dataset, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = new PvgisDatasetSnapshot
        {
            CacheKey = dataset.CacheKey, Kind = dataset.Kind, Payload = Compress(dataset.PayloadJson), PayloadSha256 = dataset.PayloadSha256,
            StoredAt = dataset.StoredAt,
        };
        var existing = await db.Set<PvgisDatasetSnapshot>().FirstOrDefaultAsync(x => x.CacheKey == dataset.CacheKey, cancellationToken);
        if (existing is null) db.Add(row);
        else db.Entry(existing).CurrentValues.SetValues(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (existing is null && DbExceptionClassifier.IsUniqueViolation(ex))
        {
            // Another instance stored the same key first: its row is an equally valid response for the same configuration.
        }
    }

    private static byte[] Compress(string json)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(Encoding.UTF8.GetBytes(json));
        return output.ToArray();
    }

    private static string Decompress(byte[] payload)
    {
        using var input = new GZipStream(new MemoryStream(payload), CompressionMode.Decompress);
        using var reader = new StreamReader(input, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
