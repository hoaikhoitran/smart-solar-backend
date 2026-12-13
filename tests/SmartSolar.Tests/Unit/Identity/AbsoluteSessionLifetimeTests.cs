using System.IdentityModel.Tokens.Jwt;
using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Identity.Login;
using SmartSolar.Modules.Identity.Options;
using SmartSolar.Modules.Identity.RefreshTokens;
using SmartSolar.Modules.Identity.Security;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Unit.Identity;

/// <summary>
/// Absolute login session (2026-12-13): 24 hours from the successful login for every role. Refresh keeps working inside the session, rotation never extends
/// it, access tokens never validate after it (they end <see cref="JwtOptions.ClockSkewSeconds"/> before it, the skew the API tolerates), and logout /
/// revocation still end it at once.
/// </summary>
public class AbsoluteSessionLifetimeTests
{
    private const string Password = "correct horse battery";

    private static async Task<(IdentityTestContext Ctx, LoginResult Login)> SignedInAsync(IdentityTestContext ctx)
    {
        await ctx.SeedActiveUserAsync("person@example.com", Password);
        var login = await ctx.CreateLoginHandler().HandleAsync(new LoginCommand("person@example.com", Password), CancellationToken.None);
        ctx.Db.ChangeTracker.Clear();
        return (ctx, login);
    }

    private static DateTimeOffset Exp(string jwt) => new JwtSecurityTokenHandler().ReadJwtToken(jwt).ValidTo;

    [Fact]
    public async Task Login_starts_a_24_hour_session_and_the_access_token_stays_short_lived()
    {
        await using var ctx = new IdentityTestContext();
        var before = DateTimeOffset.UtcNow;
        var (_, login) = await SignedInAsync(ctx);

        Assert.InRange(login.RefreshTokenExpiresAt, before.AddHours(24), DateTimeOffset.UtcNow.AddHours(24));
        Assert.InRange(login.AccessTokenExpiresAt, before.AddMinutes(14), DateTimeOffset.UtcNow.AddMinutes(15));   // not extended to 24 h
        Assert.InRange(Exp(login.AccessToken), login.AccessTokenExpiresAt.UtcDateTime.AddSeconds(-1), login.AccessTokenExpiresAt.UtcDateTime.AddSeconds(1));
    }

    [Fact]
    public async Task Refresh_rotates_inside_the_session_but_never_extends_it()
    {
        await using var ctx = new IdentityTestContext();
        var (_, login) = await SignedInAsync(ctx);
        var handler = ctx.CreateRefreshTokenHandler();

        var first = await handler.HandleAsync(new RefreshTokenCommand(login.RefreshToken), CancellationToken.None);
        var second = await handler.HandleAsync(new RefreshTokenCommand(first.RefreshToken), CancellationToken.None);

        Assert.Equal(RefreshOutcome.Succeeded, second.Outcome);
        Assert.NotEqual(login.RefreshToken, first.RefreshToken);
        // The stored expiry is the login's absolute end on every rotated token.
        Assert.Equal(login.RefreshTokenExpiresAt, first.RefreshTokenExpiresAt);
        Assert.Equal(login.RefreshTokenExpiresAt, second.RefreshTokenExpiresAt);
        ctx.Db.ChangeTracker.Clear();
        Assert.Equal(login.RefreshTokenExpiresAt, (await ctx.Db.RefreshTokens.SingleAsync(t => t.TokenHash == SecureTokenFactory.Hash(second.RefreshToken))).ExpiresAt);
    }

    [Fact]
    public async Task Near_the_session_end_the_access_token_ends_before_the_session_and_after_it_refresh_is_refused()
    {
        await using var ctx = new IdentityTestContext();
        var user = await ctx.SeedActiveUserAsync("person@example.com", Password);
        var handler = ctx.CreateRefreshTokenHandler();

        // 5 minutes left in the session: refresh still works, but the new access token ends 30 s before the session (not 15 minutes later).
        var nearEnd = ctx.SecureTokens.Create();
        var sessionEnd = DateTimeOffset.UtcNow.AddMinutes(5);
        await ctx.SeedRefreshTokenAsync(user.Id, nearEnd.TokenHash, sessionEnd);
        var refreshed = await handler.HandleAsync(new RefreshTokenCommand(nearEnd.RawToken), CancellationToken.None);
        Assert.Equal(RefreshOutcome.Succeeded, refreshed.Outcome);
        Assert.Equal(sessionEnd, refreshed.RefreshTokenExpiresAt);
        Assert.True(refreshed.AccessTokenExpiresAt <= sessionEnd.AddSeconds(-JwtOptions.ClockSkewSeconds));
        Assert.True(Exp(refreshed.AccessToken) <= sessionEnd.AddSeconds(-JwtOptions.ClockSkewSeconds).UtcDateTime.AddSeconds(1));

        // Session over: the refresh token is refused and nothing is issued.
        var over = ctx.SecureTokens.Create();
        await ctx.SeedRefreshTokenAsync(user.Id, over.TokenHash, DateTimeOffset.UtcNow.AddSeconds(-1));
        var refused = await handler.HandleAsync(new RefreshTokenCommand(over.RawToken), CancellationToken.None);
        Assert.Equal(RefreshOutcome.Invalid, refused.Outcome);
        Assert.Equal(string.Empty, refused.AccessToken);
    }

    [Fact]
    public async Task A_token_issued_before_the_absolute_session_is_capped_once_at_24_hours()
    {
        await using var ctx = new IdentityTestContext();
        var user = await ctx.SeedActiveUserAsync("person@example.com", Password);
        var legacy = ctx.SecureTokens.Create();
        await ctx.SeedRefreshTokenAsync(user.Id, legacy.TokenHash, DateTimeOffset.UtcNow.AddDays(13));   // former sliding 14-day token
        var handler = ctx.CreateRefreshTokenHandler();

        var first = await handler.HandleAsync(new RefreshTokenCommand(legacy.RawToken), CancellationToken.None);
        Assert.InRange(first.RefreshTokenExpiresAt, DateTimeOffset.UtcNow.AddHours(24).AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(24));
        var second = await handler.HandleAsync(new RefreshTokenCommand(first.RefreshToken), CancellationToken.None);
        Assert.Equal(first.RefreshTokenExpiresAt, second.RefreshTokenExpiresAt);   // capped once, then absolute
    }

    [Fact]
    public async Task Logout_and_revocation_still_end_the_session_at_once()
    {
        await using var ctx = new IdentityTestContext();
        var (_, login) = await SignedInAsync(ctx);

        await ctx.CreateLogoutHandler().HandleAsync(new LogoutCommand(login.RefreshToken), CancellationToken.None);

        Assert.Equal(RefreshOutcome.Invalid,
            (await ctx.CreateRefreshTokenHandler().HandleAsync(new RefreshTokenCommand(login.RefreshToken), CancellationToken.None)).Outcome);
    }
}
