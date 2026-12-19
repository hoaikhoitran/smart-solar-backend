namespace SmartSolar.Infrastructure.ExternalProviders;

/// <summary>PVGIS 5.3 non-interactive API (PVcalc). Section "Providers:Pvgis".</summary>
public sealed class PvgisOptions
{
    public const string SectionName = "Providers:Pvgis";

    public string BaseUrl { get; set; } = "https://re.jrc.ec.europa.eu/api/v5_3/";
    public string ProviderVersion { get; set; } = "5.3";

    /// <summary>PVGIS default technology; Catalog has no technology field in V1.</summary>
    public string Technology { get; set; } = "crystSi";

    /// <summary>PVGIS default: account for terrain horizon (not local obstacles).</summary>
    public bool UseHorizon { get; set; } = true;

    public int AttemptTimeoutMilliseconds { get; set; } = 10_000;

    /// <summary>
    /// Retries after a transient failure (connection reset, timeout, 408/429/5xx). The PVGIS front end resets a large share of requests from
    /// clients it does not classify as a known tool (measured 2026-12-19: about 35–50 %, independent of our concurrency, no load signal), and a
    /// reset arrives within one round trip; 4 retries with a short backoff make a sample's failure rare (≈ 0.45⁵ ≈ 2 %) without holding the
    /// regional gate for long. 429 and 503 still honour Retry-After.
    /// </summary>
    public int MaxRetryAttempts { get; set; } = 4;
    public int RetryBaseDelayMilliseconds { get; set; } = 200;
    public int CacheHours { get; set; } = 168;

    /// <summary>
    /// User-Agent sent with every PVGIS request (an honest product token, no personal or contact data; .NET HttpClient sends none by default).
    /// The PVGIS front end (F5 BIG-IP) classifies clients by User-Agent: well-known tool signatures were never reset in the 2026-12-19
    /// measurements, while requests without one or with an unrecognised one were reset at about 35–50 % ("Connection reset by peer"). An identifier
    /// agreed with the PVGIS operators (JRC) can be configured here; the retries and regional recovery are sized for the unrecognised case.
    /// </summary>
    public string UserAgent { get; set; } = "pvgis-api-client/1.0";
}

/// <summary>NASA POWER climatology point API. Section "Providers:NasaPower".</summary>
public sealed class NasaPowerOptions
{
    public const string SectionName = "Providers:NasaPower";

    public string BaseUrl { get; set; } = "https://power.larc.nasa.gov/api/temporal/climatology/point";
    public string Community { get; set; } = "RE";
    public int StartYear { get; set; } = 2001;
    public int EndYear { get; set; } = 2020;
    public string ApiTag { get; set; } = "power-climatology-v2";

    public int AttemptTimeoutMilliseconds { get; set; } = 10_000;
    public int MaxRetryAttempts { get; set; } = 2;
    public int RetryBaseDelayMilliseconds { get; set; } = 500;
    public int CacheHours { get; set; } = 720;
}
