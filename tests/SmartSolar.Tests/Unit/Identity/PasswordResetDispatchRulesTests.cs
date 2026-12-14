using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Identity.Events;
using SmartSolar.Modules.Identity.PasswordRecovery;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Unit.Identity;

/// <summary>
/// Retry rules of the one-time-link email outbox (2026-12-14 unit-test expansion): the exponential backoff capped at five minutes and a worker pass
/// during a broker outage. Test names carry the scenario kind (<c>_N_</c>, <c>_A_</c>, <c>_B_</c>); InlineData rows carry it as a comment.
/// </summary>
public sealed class PasswordResetDispatchRulesTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Theory]
    [InlineData(1, 15)]     // N: first retry after 15 seconds
    [InlineData(2, 30)]     // N: doubles
    [InlineData(3, 60)]     // N: doubles again
    [InlineData(0, 15)]     // A: no failure recorded yet never waits less than the first delay
    [InlineData(-3, 15)]    // A: a negative attempt count is treated as the first attempt
    [InlineData(5, 240)]    // B: the last delay below the cap
    [InlineData(6, 300)]    // B: reaches the five-minute cap exactly
    [InlineData(7, 300)]    // B: stays at the cap
    [InlineData(1000, 300)] // B: a huge attempt count neither overflows nor exceeds the cap
    public void Backoff_doubles_from_15_seconds_and_is_capped_at_5_minutes(int attempts, int expectedSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), PasswordResetDispatcher.Backoff(attempts));
        Assert.True(PasswordResetDispatcher.Backoff(attempts) <= PasswordResetDispatcher.MaxBackoff);
    }

    [Fact]
    public async Task SweepAsync_A_a_broker_outage_publishes_nothing_keeps_the_row_pending_and_schedules_the_next_attempt()
    {
        await using var ctx = new IdentityTestContext();
        await ctx.SeedActiveUserAsync("person@example.com", "correct horse battery");
        ctx.Publisher.ThrowOnPublish = new InvalidOperationException("broker down");
        await ctx.CreateForgotPasswordHandler().HandleAsync(new ForgotPasswordCommand("person@example.com"), None);
        ctx.Db.ChangeTracker.Clear();
        var first = await ctx.Db.PasswordResetDispatches.AsNoTracking().SingleAsync();
        ctx.Clock.Now = first.NextAttemptAt;

        var swept = await ctx.CreatePasswordResetDispatcher().SweepAsync(10, None);

        Assert.Equal((0, 0), swept);
        ctx.Db.ChangeTracker.Clear();
        var row = await ctx.Db.PasswordResetDispatches.AsNoTracking().SingleAsync();
        Assert.Equal((PasswordResetDispatchStatuses.Pending, first.PublishAttempts + 1), (row.Status, row.PublishAttempts));
        Assert.Equal(ctx.Clock.GetUtcNow() + PasswordResetDispatcher.Backoff(row.PublishAttempts), row.NextAttemptAt);
        Assert.Equal(nameof(InvalidOperationException), row.LastError);
        Assert.NotNull(row.ResetUrl);                                                   // kept for the retry, erased only once published or expired
        Assert.Empty(ctx.Publisher.PublishedOf<PasswordResetRequestedEvent>());
    }
}
