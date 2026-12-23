using Microsoft.Extensions.Logging;

namespace SmartSolar.Modules.SolarSimulation.Regional;

/// <summary>
/// Provisions the configured PV reference configurations (<see cref="RegionalBaselineOptions.PreloadPvConfigurations"/>): each must end as a
/// COMPLETE aggregate, which the provider caches and persists. A failed or degraded attempt is repeated after a pause; the samples PVGIS did
/// return stay in the per-sample cache, so a later attempt only requests the missing ones. Nothing is lowered or filled in.
/// </summary>
public static class RegionalBaselinePreloader
{
    /// <summary>The number of configurations provisioned COMPLETE.</summary>
    public static async Task<int> PreloadPvAsync(IRegionalSolarBaselineProvider provider, IReadOnlyList<RegionalPvPreloadConfiguration> configurations,
        int attempts, TimeSpan attemptTimeout, TimeSpan retryDelay, ILogger logger, CancellationToken cancellationToken)
    {
        var complete = 0;
        foreach (var configuration in configurations)
        {
            var request = configuration.ToRequest();
            for (var attempt = 1; attempt <= Math.Max(1, attempts); attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RegionalPvResult result;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    timeout.CancelAfter(attemptTimeout);
                    try
                    {
                        result = await provider.GetPvBaselineAsync(request, timeout.Token);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        result = new RegionalPvResult(null, new Energy.ProviderFailure(Energy.ProviderFailureCodes.Timeout, "The preload attempt timed out."), null);
                    }
                }

                if (result.Baseline?.Coverage.Quality == RegionalQualities.Complete)
                {
                    complete++;
                    logger.LogInformation("Regional PVGIS baseline provisioned: loss {Loss} %, tilt {Tilt}°, azimuth {Azimuth}°, {Mounting} (attempt {Attempt}).",
                        request.SystemLossPercent, request.TiltDegree, request.CompassAzimuthDegree, request.MountingPlace, attempt);
                    break;
                }

                logger.LogWarning("Regional PVGIS baseline preload attempt {Attempt}/{Attempts} incomplete for loss {Loss} %, tilt {Tilt}°, azimuth {Azimuth}°, {Mounting}: {Reason}.",
                    attempt, attempts, request.SystemLossPercent, request.TiltDegree, request.CompassAzimuthDegree, request.MountingPlace,
                    result.Failure?.Code ?? result.Baseline?.Coverage.Quality);
                if (attempt < attempts) await Task.Delay(retryDelay, cancellationToken);
            }
        }
        return complete;
    }
}
