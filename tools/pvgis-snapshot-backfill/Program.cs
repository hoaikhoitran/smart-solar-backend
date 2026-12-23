// One-time Redis → PostgreSQL copy of the valid PVGIS datasets the API cached before pvgis_dataset_snapshot existed.
//
//   dotnet SmartSolar.PvgisSnapshotBackfill.dll [--app-dir /app] [--apply]
//
// Without --apply it is a dry run: it only reads Redis and PostgreSQL and prints what it would import. Configuration is read exactly as the API
// reads it: <app-dir>/appsettings.json, appsettings.{ASPNETCORE_ENVIRONMENT}.json, then environment variables (run it inside the API container,
// so ConnectionStrings__DefaultConnection, Redis__* and the regional dataset under <app-dir> are the API's own). Exit code 0 = done,
// 1 = bad usage or configuration, 2 = an imported row failed verification.

using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SmartSolar.Infrastructure;
using SmartSolar.Modules.SolarSimulation.Options;
using SmartSolar.Modules.SolarSimulation.Regional;
using SmartSolar.Tools.PvgisSnapshotBackfill;

var apply = args.Contains("--apply");
var appDirIndex = Array.IndexOf(args, "--app-dir");
var appDir = appDirIndex >= 0 && appDirIndex + 1 < args.Length ? args[appDirIndex + 1] : "/app";
if (args.Except(["--apply", "--app-dir", appDir]).Any())
{
    Console.Error.WriteLine("Usage: dotnet SmartSolar.PvgisSnapshotBackfill.dll [--app-dir /app] [--apply]");
    return 1;
}

var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Production";
var configuration = new ConfigurationBuilder()
    .AddJsonFile(Path.Combine(appDir, "appsettings.json"), optional: false)
    .AddJsonFile(Path.Combine(appDir, $"appsettings.{environment}.json"), optional: true)
    .AddEnvironmentVariables()
    .Build();

try
{
    await using var services = BackfillHost.Build(configuration);
    var backfill = BackfillHost.Create(services, configuration, appDir);
    Console.WriteLine($"PVGIS snapshot backfill ({(apply ? "APPLY" : "dry run")}), environment {environment}, Redis prefix '{BackfillHost.InstanceName(configuration)}', {DateTimeOffset.UtcNow:O}");
    var report = await backfill.RunAsync(apply, CancellationToken.None);
    BackfillHost.Print(report, Console.Out);
    return report.Failed ? 2 : 0;
}
catch (Exception ex) when (ex is InvalidOperationException or Microsoft.Extensions.Options.OptionsValidationException)
{
    Console.Error.WriteLine($"Configuration error: {ex.Message}");
    return 1;
}

namespace SmartSolar.Tools.PvgisSnapshotBackfill
{
    public static class BackfillHost
    {
        /// <summary>The API's own registrations (<see cref="DependencyInjection.AddInfrastructure"/>): DbContext, Redis cache store, dataset store.</summary>
        public static ServiceProvider Build(IConfiguration configuration)
        {
            if (!configuration.GetValue<bool>("Redis:Enabled"))
                throw new InvalidOperationException("Redis:Enabled is false in this configuration: there is no shared cache to copy from.");
            var services = new ServiceCollection();
            services.AddSingleton(configuration);
            services.AddLogging(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Warning));
            services.AddInfrastructure(configuration);
            return services.BuildServiceProvider();
        }

        public static PvgisSnapshotBackfill Create(IServiceProvider services, IConfiguration configuration, string appDir,
            RegionalBaselineRuntime? runtime = null)
        {
            var options = new SolarSimulationOptions();
            configuration.GetSection(SolarSimulationOptions.SectionName).Bind(options);
            runtime ??= RegionalBaselineRuntime.Create(options.RegionalBaseline, appDir);
            return new PvgisSnapshotBackfill(services, InstanceName(configuration), runtime.Options, runtime.Dataset, TimeProvider.System);
        }

        /// <summary>The prefix the API's IDistributedCache puts before every key (DependencyInjection.AddCaching).</summary>
        public static string InstanceName(IConfiguration configuration)
            => configuration["Redis:InstanceName"] is { } name && !string.IsNullOrWhiteSpace(name) ? name : "SmartSolar:";

        public static void Print(BackfillReport report, TextWriter output)
        {
            foreach (var e in report.Entries)
                output.WriteLine(string.Join(" | ", e.Action, e.Kind, $"ttl {Ttl(e.RemainingTtl)}", $"stored_at {e.StoredAt?.ToString("O") ?? "-"}", e.CacheKey,
                    e.Note ?? ""));
            output.WriteLine();
            output.WriteLine("Summary (Redis entries by kind and action):");
            foreach (var g in report.Entries.GroupBy(e => (e.Kind, e.Action)).OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Action))
                output.WriteLine($"  {g.Key.Kind,-12} {g.Key.Action,-36} {g.Count(),5}");
            output.WriteLine($"  {"TOTAL",-12} {"scanned",-36} {report.Entries.Count,5}");
            var shortest = report.Entries.Where(e => e.RemainingTtl is not null && e.Action is BackfillActions.WouldImport or BackfillActions.Imported)
                .Select(e => e.RemainingTtl!.Value).DefaultIfEmpty().Min();
            if (shortest > TimeSpan.Zero) output.WriteLine($"  shortest remaining TTL of an importable entry: {Ttl(shortest)}");
            output.WriteLine("PostgreSQL pvgis_dataset_snapshot rows by kind:");
            foreach (var kind in new[] { "REGIONAL_PV", "PVCALC", "HOURLY" })
                output.WriteLine($"  {kind,-12} {report.StoredRowsByKind.GetValueOrDefault(kind),5}");
            if (!report.Applied) output.WriteLine("Dry run: nothing was written. Re-run with --apply to import the WOULD_IMPORT entries.");
            if (report.Failed) output.WriteLine("ERROR: at least one imported row failed verification (see FAILED_VERIFICATION).");
        }

        private static string Ttl(TimeSpan? ttl)
            => ttl is not { } t ? "none" : $"{(int)t.TotalHours}h{t.Minutes:00}m".ToString(CultureInfo.InvariantCulture);
    }
}
