using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SmartSolar.Modules.SolarSimulation.Energy;
using SmartSolar.Modules.SolarSimulation.Regional;
using SmartSolar.Tests.TestSupport;
using Xunit.Abstractions;

namespace SmartSolar.Tests.Unit.SolarSimulation;

/// <summary>
/// The fixed regional reference yields seeded into pvgis_dataset_snapshot (guides/SMARTSOLAR_PVGIS_REGIONAL_REFERENCE_SEED.sql) are exactly
/// what the API's own code builds from the repository's real PVGIS data: free = the aggregate of the 26 recorded PVGIS responses (1 kWp,
/// 14 %, 10°, south), equal to the published convergence evidence; building = the published evidence aggregate (1 kWp, 14 %, 25°, east).
/// </summary>
public sealed class RegionalReferenceSeedTests(ITestOutputHelper output)
{
    private static readonly string Root = FindRoot();
    private static string SeedPath => Path.Combine(Root, "guides", "SMARTSOLAR_PVGIS_REGIONAL_REFERENCE_SEED.sql");

    public static RegionalPvRequest FreeRequest => new(14m, 10m, 180m, PvgisMountingPlaces.Free);
    public static RegionalPvRequest BuildingRequest => new(14m, 25m, 90m, PvgisMountingPlaces.Building);

    /// <summary>Computed at the responses' retrieval time, so the seed is reproducible.</summary>
    public static async Task<RegionalPvBaseline> FreeReferenceAsync()
    {
        var b = (await RegionalTestSupport.Provider(new FakePvEnergyEstimator { Handler = RegionalTestSupport.RealPvHandler() }, new FakeClimateContextProvider())
            .GetPvBaselineAsync(FreeRequest, CancellationToken.None)).Baseline!;
        return b with { ComputedAt = b.ProviderRetrievedTo };
    }

    public static RegionalPvBaseline BuildingReference()
    {
        var monthly = Evidence("convergence-tilt25-east-building.json").Select((y, i) => new RegionalMonthlyYield(i + 1, y, null)).ToList();
        var retrieved = new DateTimeOffset(2026, 11, 24, 0, 0, 0, TimeSpan.Zero);
        var samples = RegionalTestSupport.SampleCount;
        return new RegionalPvBaseline(monthly, monthly.Sum(m => m.SpecificYieldKwhPerKwp), 1m,
            new RegionalCoverage(samples, samples, 1m, RegionalQualities.Complete, []),
            new PvProviderMetadata("PVGIS", "5.3", "PVGIS-ERA5", null, 2005, 2023, null, PvgisMountingPlaces.Building, "crystSi", true, 1m, 14m, 25m, -90m, retrieved),
            ["PVGIS-ERA5"], 2005, 2023, retrieved, retrieved, retrieved);
    }

    /// <summary>The two rows as stored (key, kind, payload JSON + SHA-256, stored_at = retrieval time, so PVGIS stays first for those keys).</summary>
    public static async Task<IReadOnlyList<PvgisDataset>> RowsAsync()
    {
        var provider = RegionalTestSupport.Provider(new FakePvEnergyEstimator(), new FakeClimateContextProvider());
        var free = await FreeReferenceAsync();
        var building = BuildingReference();
        return
        [
            PersistentDatasetCache.Create(provider.PvKey(RegionalTestSupport.Dataset, FreeRequest), PvgisDatasetKinds.RegionalPv, free, free.ProviderRetrievedTo),
            PersistentDatasetCache.Create(provider.PvKey(RegionalTestSupport.Dataset, BuildingRequest), PvgisDatasetKinds.RegionalPv, building, building.ProviderRetrievedTo),
        ];
    }

    [Fact]
    public async Task The_seed_holds_exactly_the_reference_yields_built_from_the_repository_PVGIS_data()
    {
        var free = await FreeReferenceAsync();
        Assert.True(RegionalBaselineValidation.IsCompletePv(free, RegionalTestSupport.Dataset, 1m));
        Assert.True(RegionalBaselineValidation.IsCompletePv(BuildingReference(), RegionalTestSupport.Dataset, 1m));
        // The 26 raw responses reproduce the published 20 km evidence aggregate, so the building evidence uses the same dataset and weights.
        Assert.All(free.Monthly.Zip(Evidence("convergence-tilt10-south-free.json")), x => Assert.Equal(x.Second, Math.Round(x.First.SpecificYieldKwhPerKwp, 4)));

        var rows = await RowsAsync();
        foreach (var r in rows)
            output.WriteLine($"  ('{r.CacheKey}', '{r.Kind}', decode('{Gzip(r.PayloadJson)}', 'base64'), '{r.PayloadSha256}', '{r.StoredAt:O}'),");

        var sql = File.ReadAllText(SeedPath);
        var seeded = Regex.Matches(sql, @"\('([^']+)', '([A-Z_]+)', decode\('([^']+)', 'base64'\), '([0-9a-f]{64})', '([^']+)'\)")
            .Select(m => (Key: m.Groups[1].Value, Kind: m.Groups[2].Value, Json: Gunzip(m.Groups[3].Value), Sha: m.Groups[4].Value,
                At: DateTimeOffset.Parse(m.Groups[5].Value)))
            .ToList();
        Assert.Equal(rows.Select(r => (r.CacheKey, r.Kind, r.PayloadJson, r.PayloadSha256, r.StoredAt)), seeded.Select(s => (s.Key, s.Kind, s.Json, s.Sha, s.At)));
    }

    private static IReadOnlyList<decimal> Evidence(string file)
        => JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "tools", "regional-baseline", "evidence", file))).RootElement
            .GetProperty("grids").GetProperty("m20").GetProperty("monthlySpecificYieldKwhPerKwp").EnumerateArray().Select(x => x.GetDecimal()).ToList();

    private static string Gzip(string json)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true)) gzip.Write(Encoding.UTF8.GetBytes(json));
        return Convert.ToBase64String(output.ToArray());
    }

    private static string Gunzip(string base64)
    {
        using var input = new GZipStream(new MemoryStream(Convert.FromBase64String(base64)), CompressionMode.Decompress);
        using var reader = new StreamReader(input, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "SmartSolar.sln"))) return d.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }
}
