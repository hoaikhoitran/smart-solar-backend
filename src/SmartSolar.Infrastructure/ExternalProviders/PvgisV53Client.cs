using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.Timeout;
using SmartSolar.Modules.Common.Caching;
using SmartSolar.Modules.SolarSimulation.Energy;
using SmartSolar.Modules.SolarSimulation.Geometry;

namespace SmartSolar.Infrastructure.ExternalProviders;

/// <summary>
/// Version-specific adapter for the PVGIS 5.3 PVcalc tool (GET, JSON output). Converts
/// SmartSolar compass azimuth to the PVGIS south-based aspect. Successful results (PVcalc and seriescalc) are
/// cached by every parameter in the shared cache and the durable dataset store (<see cref="PersistentDatasetCache"/>);
/// when PVGIS fails, times out or the caller's budget ends, the last valid stored response of the same parameters is
/// returned. Failures are never cached, never stored and never turned into zero energy.
/// </summary>
public sealed class PvgisV53Client : IPvEnergyEstimator
{
    private readonly HttpClient _http;
    private readonly PvgisOptions _options;
    private readonly ILogger<PvgisV53Client> _logger;
    private readonly PersistentDatasetCache _datasets;

    public PvgisV53Client(HttpClient http, ICacheStore cache, IOptions<PvgisOptions> options, ILogger<PvgisV53Client> logger,
        IPvgisDatasetStore? store = null, TimeProvider? time = null)
    {
        _http = http;
        _options = options.Value;
        _logger = logger;
        _datasets = new PersistentDatasetCache(cache, store, time ?? TimeProvider.System, logger);
    }

    private TimeSpan CacheDuration => TimeSpan.FromHours(_options.CacheHours);

    public PvEnergySettings Settings => new("PVGIS", _options.ProviderVersion, _options.Technology, _options.UseHorizon);

    public async Task<PvEnergyResult> EstimateAsync(PvEnergyRequest request, CancellationToken cancellationToken)
    {
        var aspect = Math.Round((decimal)AzimuthConvention.ToPvgisAspect((double)request.CompassAzimuthDegree), 2);
        var latitude = Math.Round(request.Latitude, 4);
        var longitude = Math.Round(request.Longitude, 4);
        var peakPower = Math.Round(request.PeakPowerKwp, 3);
        var key = string.Join(':', "solar", "pvgis", _options.ProviderVersion,
            JsonReading.Invariant(latitude), JsonReading.Invariant(longitude), JsonReading.Invariant(peakPower),
            JsonReading.Invariant(request.SystemLossPercent), JsonReading.Invariant(request.TiltDegree),
            JsonReading.Invariant(aspect), request.MountingPlace, _options.Technology, _options.UseHorizon ? "h1" : "h0");

        var cached = await _datasets.GetCachedAsync<PvEnergyEstimate>(key, cancellationToken);
        if (cached is not null)
        {
            _datasets.EnsureStored(key, PvgisDatasetKinds.Pvcalc, cached, PvgisDatasetValidation.IsValidEstimate);
            return PvEnergyResult.Success(cached);
        }

        var stored = await _datasets.LoadAsync<PvEnergyEstimate>(key, PvgisDatasetKinds.Pvcalc, CacheDuration, PvgisDatasetValidation.IsValidEstimate,
            cancellationToken);
        if (stored is { Fresh: true })
        {
            await _datasets.CacheAsync(key, stored.Value, CacheDuration);
            return PvEnergyResult.Success(stored.Value);
        }

        PvEnergyResult result;
        try
        {
            result = await RequestEstimateAsync(request, latitude, longitude, peakPower, aspect, key, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && stored is not null)
        {
            return PvEnergyResult.Success(await _datasets.FallbackAsync(key, stored, ProviderFailureCodes.Timeout)) with { FromStoredFallback = true };
        }
        return result.Succeeded || stored is null
            ? result
            : PvEnergyResult.Success(await _datasets.FallbackAsync(key, stored, result.Failure?.Code)) with { FromStoredFallback = true };
    }

    private async Task<PvEnergyResult> RequestEstimateAsync(PvEnergyRequest request, decimal latitude, decimal longitude, decimal peakPower, decimal aspect,
        string key, CancellationToken cancellationToken)
    {
        var url = "PVcalc"
            + $"?lat={JsonReading.Invariant(latitude)}&lon={JsonReading.Invariant(longitude)}"
            + $"&peakpower={JsonReading.Invariant(peakPower)}&loss={JsonReading.Invariant(request.SystemLossPercent)}"
            + $"&angle={JsonReading.Invariant(request.TiltDegree)}&aspect={JsonReading.Invariant(aspect)}"
            + $"&mountingplace={request.MountingPlace}&pvtechchoice={_options.Technology}"
            + $"&usehorizon={(_options.UseHorizon ? 1 : 0)}&outputformat=json";

        try
        {
            using var response = await _http.GetAsync(url, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return MapHttpFailure(response.StatusCode, body);
            }

            using var document = JsonDocument.Parse(body);
            var estimate = Parse(document.RootElement, request, peakPower, aspect);
            if (estimate is null)
            {
                _logger.LogWarning("PVGIS returned a response without the expected monthly and annual energy fields.");
                return PvEnergyResult.Fail(ProviderFailureCodes.ResponseInvalid, "PVGIS response is missing monthly or annual energy values.");
            }

            await _datasets.SaveAsync(key, PvgisDatasetKinds.Pvcalc, estimate, CacheDuration);
            return PvEnergyResult.Success(estimate);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return PvEnergyResult.Fail(ProviderFailureCodes.Timeout, "PVGIS did not respond in time.");
        }
        catch (TimeoutRejectedException)
        {
            return PvEnergyResult.Fail(ProviderFailureCodes.Timeout, "PVGIS did not respond in time.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "PVGIS request failed ({HttpRequestError}).", ex.HttpRequestError);
            return PvEnergyResult.Fail(ProviderFailureCodes.Unavailable, "PVGIS could not be reached.");
        }
        catch (JsonException)
        {
            _logger.LogWarning("PVGIS returned malformed JSON.");
            return PvEnergyResult.Fail(ProviderFailureCodes.ResponseInvalid, "PVGIS returned malformed JSON.");
        }
    }

    /// <summary>
    /// PVGIS 5.3 seriescalc with pvcalculation=1 and components=1: hourly P (W), Gb(i), Gd(i), Gr(i) (W/m²) and H_sun (°) for the
    /// same system parameters as PVcalc. Timestamps are UTC. Cached and stored under every parameter sent (as PVcalc).
    /// </summary>
    public async Task<PvHourlyResult> GetHourlySeriesAsync(PvHourlyRequest request, CancellationToken cancellationToken)
    {
        var aspect = Math.Round((decimal)AzimuthConvention.ToPvgisAspect((double)request.CompassAzimuthDegree), 2);
        var latitude = JsonReading.Invariant(Math.Round(request.Latitude, 4));
        var longitude = JsonReading.Invariant(Math.Round(request.Longitude, 4));
        var peakPower = JsonReading.Invariant(Math.Round(request.PeakPowerKwp, 3));
        var key = string.Join(':', "solar", "pvgis-hourly", _options.ProviderVersion, latitude, longitude, peakPower,
            JsonReading.Invariant(request.SystemLossPercent), JsonReading.Invariant(request.TiltDegree), JsonReading.Invariant(aspect), request.MountingPlace,
            _options.Technology, _options.UseHorizon ? "h1" : "h0", $"{request.StartYear}-{request.EndYear}");
        bool IsValid(PvHourlySeries s) => PvgisDatasetValidation.IsValidHourly(s, request.StartYear, request.EndYear);

        var cached = await _datasets.GetCachedAsync<PvHourlySeries>(key, cancellationToken);
        if (cached is not null)
        {
            _datasets.EnsureStored(key, PvgisDatasetKinds.Hourly, cached, IsValid);
            return PvHourlyResult.Success(cached);
        }

        var stored = await _datasets.LoadAsync<PvHourlySeries>(key, PvgisDatasetKinds.Hourly, CacheDuration, IsValid, cancellationToken);
        if (stored is { Fresh: true })
        {
            await _datasets.CacheAsync(key, stored.Value, CacheDuration);
            return PvHourlyResult.Success(stored.Value);
        }

        var url = "seriescalc"
            + $"?lat={latitude}&lon={longitude}"
            + $"&pvcalculation=1&components=1&peakpower={peakPower}"
            + $"&loss={JsonReading.Invariant(request.SystemLossPercent)}"
            + $"&angle={JsonReading.Invariant(request.TiltDegree)}&aspect={JsonReading.Invariant(aspect)}"
            + $"&mountingplace={request.MountingPlace}&pvtechchoice={_options.Technology}"
            + $"&usehorizon={(_options.UseHorizon ? 1 : 0)}&startyear={request.StartYear}&endyear={request.EndYear}&outputformat=json";

        PvHourlyResult result;
        try
        {
            result = await RequestHourlyAsync(url, request, aspect, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && stored is not null)
        {
            return PvHourlyResult.Success(await _datasets.FallbackAsync(key, stored, ProviderFailureCodes.Timeout)) with { FromStoredFallback = true };
        }
        if (result.Succeeded)
        {
            if (IsValid(result.Series!)) await _datasets.SaveAsync(key, PvgisDatasetKinds.Hourly, result.Series!, CacheDuration);
            return result;
        }
        return stored is null
            ? result
            : PvHourlyResult.Success(await _datasets.FallbackAsync(key, stored, result.Failure?.Code)) with { FromStoredFallback = true };
    }

    private async Task<PvHourlyResult> RequestHourlyAsync(string url, PvHourlyRequest request, decimal aspect, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(url, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var failure = MapHttpFailure(response.StatusCode, body).Failure!;
                return PvHourlyResult.Fail(failure.Code, failure.Message);
            }

            using var document = JsonDocument.Parse(body);
            var series = ParseHourly(document.RootElement, request, aspect);
            if (series is null)
            {
                _logger.LogWarning("PVGIS seriescalc returned a response without valid hourly P, Gb(i), Gd(i), Gr(i) and H_sun values.");
                return PvHourlyResult.Fail(ProviderFailureCodes.ResponseInvalid, "PVGIS hourly response is missing or has invalid hourly values.");
            }
            return PvHourlyResult.Success(series);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return PvHourlyResult.Fail(ProviderFailureCodes.Timeout, "PVGIS did not respond in time.");
        }
        catch (TimeoutRejectedException)
        {
            return PvHourlyResult.Fail(ProviderFailureCodes.Timeout, "PVGIS did not respond in time.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "PVGIS seriescalc request failed ({HttpRequestError}).", ex.HttpRequestError);
            return PvHourlyResult.Fail(ProviderFailureCodes.Unavailable, "PVGIS could not be reached.");
        }
        catch (JsonException)
        {
            _logger.LogWarning("PVGIS seriescalc returned malformed JSON.");
            return PvHourlyResult.Fail(ProviderFailureCodes.ResponseInvalid, "PVGIS returned malformed JSON.");
        }
    }

    /// <summary>Parses outputs.hourly; null when any row is incomplete, non-finite or negative (never turned into zero energy).</summary>
    private PvHourlySeries? ParseHourly(JsonElement root, PvHourlyRequest request, decimal aspect)
    {
        if (JsonReading.Path(root, "outputs", "hourly") is not { ValueKind: JsonValueKind.Array } hours) return null;

        var records = new List<PvHourlyRecord>();
        foreach (var item in hours.EnumerateArray())
        {
            // "time" is "YYYYMMDD:HHMM" in UTC; the row belongs to the UTC hour HH.
            var time = JsonReading.String(JsonReading.Path(item, "time"));
            if (time is not { Length: 13 } || time[8] != ':'
                || !int.TryParse(time[..4], out var year) || !int.TryParse(time[4..6], out var month) || !int.TryParse(time[6..8], out var day)
                || !int.TryParse(time[9..11], out var hour) || !int.TryParse(time[11..13], out var minute)
                || month is < 1 or > 12 || hour is < 0 or > 23 || minute is < 0 or > 59 || day < 1 || day > DateTime.DaysInMonth(year, month))
                return null;

            var power = Number(item, "P");
            var beam = Number(item, "Gb(i)");
            var diffuse = Number(item, "Gd(i)");
            var reflected = Number(item, "Gr(i)");
            var sunHeight = Number(item, "H_sun");
            if (power is not >= 0 || beam is not >= 0 || diffuse is not >= 0 || reflected is not >= 0 || sunHeight is null) return null;

            records.Add(new PvHourlyRecord(new DateTimeOffset(year, month, day, hour, 0, 0, TimeSpan.Zero), minute,
                power.Value, beam.Value, diffuse.Value, reflected.Value, sunHeight.Value));
        }
        if (records.Count == 0) return null;

        var meteo = JsonReading.Path(root, "inputs", "meteo_data");
        var metadata = new PvProviderMetadata(
            "PVGIS",
            _options.ProviderVersion,
            meteo is { } m1 ? JsonReading.String(JsonReading.Path(m1, "radiation_db")) : null,
            meteo is { } m2 ? JsonReading.String(JsonReading.Path(m2, "meteo_db")) : null,
            meteo is { } m3 ? JsonReading.Int(JsonReading.Path(m3, "year_min")) ?? request.StartYear : request.StartYear,
            meteo is { } m4 ? JsonReading.Int(JsonReading.Path(m4, "year_max")) ?? request.EndYear : request.EndYear,
            meteo is { } m5 ? JsonReading.String(JsonReading.Path(m5, "horizon_db")) : null,
            request.MountingPlace,
            _options.Technology,
            _options.UseHorizon,
            Math.Round(request.PeakPowerKwp, 3),
            request.SystemLossPercent,
            request.TiltDegree,
            aspect,
            DateTimeOffset.UtcNow);
        return new PvHourlySeries(records, metadata);
    }

    private static double? Number(JsonElement item, string name)
        => JsonReading.Path(item, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var number) && double.IsFinite(number)
            ? number
            : null;

    private PvEnergyResult MapHttpFailure(HttpStatusCode status, string body)
    {
        var message = TryReadMessage(body);
        _logger.LogWarning("PVGIS returned HTTP {StatusCode}: {ProviderMessage}", (int)status, message);

        return status switch
        {
            HttpStatusCode.BadRequest when message?.Contains("spatial coverage", StringComparison.OrdinalIgnoreCase) == true
                => PvEnergyResult.Fail(ProviderFailureCodes.LocationNotCovered, message),
            HttpStatusCode.BadRequest
                => PvEnergyResult.Fail(ProviderFailureCodes.RejectedRequest, message ?? "PVGIS rejected the request."),
            HttpStatusCode.TooManyRequests
                => PvEnergyResult.Fail(ProviderFailureCodes.RateLimited, "PVGIS rate limit reached."),
            _ => PvEnergyResult.Fail(ProviderFailureCodes.Unavailable, $"PVGIS returned HTTP {(int)status}."),
        };
    }

    private static string? TryReadMessage(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var message = JsonReading.String(JsonReading.Path(document.RootElement, "message"));
            return message is null ? null : message.Length > 300 ? message[..300] : message;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private PvEnergyEstimate? Parse(JsonElement root, PvEnergyRequest request, decimal peakPower, decimal aspect)
    {
        if (JsonReading.Path(root, "outputs", "monthly", "fixed") is not { ValueKind: JsonValueKind.Array } months
            || JsonReading.Path(root, "outputs", "totals", "fixed") is not { ValueKind: JsonValueKind.Object } totals)
        {
            return null;
        }

        var monthly = new List<PvMonthlyEnergy>();
        foreach (var item in months.EnumerateArray())
        {
            var month = JsonReading.Int(JsonReading.Path(item, "month"));
            var energy = JsonReading.Decimal(JsonReading.Path(item, "E_m"));
            if (month is not (>= 1 and <= 12) || energy is not >= 0) return null;

            monthly.Add(new PvMonthlyEnergy(
                month.Value,
                energy.Value,
                JsonReading.Decimal(JsonReading.Path(item, "SD_m")),
                JsonReading.Decimal(JsonReading.Path(item, "H(i)_m"))));
        }

        if (monthly.Count != 12 || monthly.Select(m => m.Month).Distinct().Count() != 12) return null;

        var annual = JsonReading.Decimal(JsonReading.Path(totals, "E_y"));
        if (annual is not >= 0) return null;

        var meteo = JsonReading.Path(root, "inputs", "meteo_data");
        var metadata = new PvProviderMetadata(
            "PVGIS",
            _options.ProviderVersion,
            meteo is { } m1 ? JsonReading.String(JsonReading.Path(m1, "radiation_db")) : null,
            meteo is { } m2 ? JsonReading.String(JsonReading.Path(m2, "meteo_db")) : null,
            meteo is { } m3 ? JsonReading.Int(JsonReading.Path(m3, "year_min")) : null,
            meteo is { } m4 ? JsonReading.Int(JsonReading.Path(m4, "year_max")) : null,
            meteo is { } m5 ? JsonReading.String(JsonReading.Path(m5, "horizon_db")) : null,
            request.MountingPlace,
            _options.Technology,
            _options.UseHorizon,
            peakPower,
            request.SystemLossPercent,
            request.TiltDegree,
            aspect,
            DateTimeOffset.UtcNow);

        return new PvEnergyEstimate(
            annual.Value,
            JsonReading.Decimal(JsonReading.Path(totals, "SD_y")),
            JsonReading.Decimal(JsonReading.Path(totals, "H(i)_y")),
            JsonReading.Decimal(JsonReading.Path(totals, "l_total")),
            monthly.OrderBy(x => x.Month).ToList(),
            metadata);
    }
}
