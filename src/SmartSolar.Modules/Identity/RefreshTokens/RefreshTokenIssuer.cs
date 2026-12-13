using SmartSolar.Modules.Identity.Contracts.Persistence;
using SmartSolar.Modules.Identity.Entities;
using SmartSolar.Modules.Identity.Options;
using SmartSolar.Modules.Identity.Security;

namespace SmartSolar.Modules.Identity.RefreshTokens;

/// <summary>
/// Creates a refresh token and queues only its hash for persistence. Callers
/// run this inside their own transaction and hand the raw token to the client.
/// </summary>
public sealed class RefreshTokenIssuer
{
    private readonly IIdentityUnitOfWork _unitOfWork;
    private readonly SecureTokenFactory _tokenFactory;
    private readonly RefreshTokenOptions _options;

    public RefreshTokenIssuer(
        IIdentityUnitOfWork unitOfWork,
        SecureTokenFactory tokenFactory,
        RefreshTokenOptions options)
    {
        _unitOfWork = unitOfWork;
        _tokenFactory = tokenFactory;
        _options = options;
    }

    /// <summary>At login: starts a session that ends <see cref="RefreshTokenOptions.SessionLifetime"/> later.</summary>
    public IssuedRefreshToken Issue(Guid userId, DateTimeOffset now) => IssueUntil(userId, now.Add(_options.SessionLifetime));

    /// <summary>
    /// At rotation: the new token keeps the session's absolute end. A token issued before the absolute session existed (up to 14 days) is capped at
    /// <paramref name="now"/> + the session lifetime once, so every session ends within the lifetime of its first refresh after the upgrade.
    /// </summary>
    public IssuedRefreshToken Rotate(Guid userId, DateTimeOffset sessionExpiresAt, DateTimeOffset now)
    {
        var cap = now.Add(_options.SessionLifetime);
        return IssueUntil(userId, sessionExpiresAt < cap ? sessionExpiresAt : cap);
    }

    private IssuedRefreshToken IssueUntil(Guid userId, DateTimeOffset expiresAt)
    {
        var token = _tokenFactory.Create();

        _unitOfWork.AddRefreshToken(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = token.TokenHash,
            ExpiresAt = expiresAt
        });

        return new IssuedRefreshToken(token.RawToken, expiresAt);
    }
}

public sealed record IssuedRefreshToken(string RawToken, DateTimeOffset ExpiresAt);
