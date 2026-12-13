namespace SmartSolar.Modules.Identity.Options;

/// <summary>
/// Non-secret settings bound from "Auth:RefreshToken". A login session lasts at most <see cref="SessionLifetimeHours"/> from the successful login: the
/// refresh token issued at login expires then, every rotated token inherits that same expiry (rotation never extends the session), and access tokens never
/// outlive it. After it the user signs in again. (2026-12-13: replaces the former sliding 14-day "LifetimeDays".)
/// </summary>
public sealed class RefreshTokenOptions
{
    public const string SectionName = "Auth:RefreshToken";

    /// <summary>Absolute login session lifetime in hours (default 24, every role, Web and Mobile). Values below 1 are treated as 1.</summary>
    public int SessionLifetimeHours { get; set; } = 24;

    public TimeSpan SessionLifetime => TimeSpan.FromHours(Math.Max(1, SessionLifetimeHours));
}
