using ArturRios.Mosaic.Infrastructure.RateLimiting;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.Infrastructure.Tests.RateLimiting;

public class TargetRateLimiterTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));

    private TargetRateLimiter Limiter(int permits = 3, int windowSeconds = 60) =>
        new(new RateLimitOptions { Target = new RateLimitBudget(permits, TimeSpan.FromSeconds(windowSeconds)) }, _clock);

    [UnitFact]
    public void GivenATarget_WhenItsBudgetIsSpent_ThenTheNextRequestIsRefused()
    {
        // Arrange
        var limiter = Limiter(permits: 3);

        // Act
        bool[] answers = [.. Enumerable.Range(0, 4).Select(_ => limiter.TryAcquire("login", "someone@example.test"))];

        // Assert
        Assert.Equal([true, true, true, false], answers);
    }

    [UnitFact]
    public void GivenASpentBudget_WhenTheWindowEnds_ThenTheTargetMayTryAgain()
    {
        // Arrange
        var limiter = Limiter(permits: 1, windowSeconds: 60);
        limiter.TryAcquire("login", "someone@example.test");

        // Act
        _clock.Advance(TimeSpan.FromSeconds(60));
        var allowed = limiter.TryAcquire("login", "someone@example.test");

        // Assert
        Assert.True(allowed);
    }

    [UnitFact]
    public void GivenTheSameTargetWrittenDifferently_WhenRequested_ThenItSharesOneBudget()
    {
        // Arrange
        var limiter = Limiter(permits: 1);
        limiter.TryAcquire("login", "Someone@Example.Test");

        // Act
        var allowed = limiter.TryAcquire("login", "  someone@example.test ");

        // Assert
        Assert.False(allowed);
    }

    [UnitFact]
    public void GivenTwoScopes_WhenTheSameTargetIsRequestedInBoth_ThenEachHasItsOwnBudget()
    {
        // Arrange
        var limiter = Limiter(permits: 1);
        limiter.TryAcquire("login", "someone@example.test");

        // Act
        var allowed = limiter.TryAcquire("password-reset", "someone@example.test");

        // Assert
        Assert.True(allowed);
    }

    [UnitFact]
    public void GivenATableFullOfEndedWindows_WhenANewTargetArrives_ThenTheEndedOnesAreSwept()
    {
        // Arrange
        var limiter = Limiter(permits: 1, windowSeconds: 60);

        for (var index = 0; index < TargetRateLimiter.SweepThreshold; index++)
        {
            limiter.TryAcquire("login", $"target-{index}");
        }

        _clock.Advance(TimeSpan.FromSeconds(61));

        // Act
        limiter.TryAcquire("login", "a-new-target");

        // Assert
        Assert.Equal(1, limiter.TrackedTargets);
    }

    [UnitFact]
    public void GivenNoScope_WhenRequested_ThenItIsRefusedAsAProgrammingError()
    {
        // Arrange
        var limiter = Limiter();

        // Act
        Action acquiring = () => limiter.TryAcquire(" ", "someone@example.test");

        // Assert
        Assert.Throws<ArgumentException>(acquiring);
    }

    [UnitFact]
    public void GivenATargetBudget_WhenItsWindowIsAsked_ThenItIsTheConfiguredOne()
    {
        // Act
        var window = Limiter(windowSeconds: 300).Window;

        // Assert
        Assert.Equal(TimeSpan.FromSeconds(300), window);
    }

    private TargetRateLimiter RenewalLimiter() => new(new RateLimitOptions
    {
        Target = new RateLimitBudget(1, TimeSpan.FromSeconds(300)),
        Session = new RateLimitBudget(2, TimeSpan.FromSeconds(60))
    }, _clock);

    [UnitFact]
    public void GivenASessionsRenewals_WhenItsBudgetIsSpent_ThenTheNextIsRefusedUntilItsOwnWindowEnds()
    {
        // Arrange
        var limiter = RenewalLimiter();

        // Act
        bool[] answers =
            [.. Enumerable.Range(0, 3).Select(_ => limiter.TryAcquire(RateLimitScopes.SessionRenewal, "42"))];
        _clock.Advance(TimeSpan.FromSeconds(60));
        var afterTheWindow = limiter.TryAcquire(RateLimitScopes.SessionRenewal, "42");

        // Assert
        Assert.Equal([true, true, false], answers);
        Assert.True(afterTheWindow);
    }

    [UnitTheory]
    [InlineData(RateLimitScopes.SessionRenewal, 60)]
    [InlineData("login", 300)]
    public void GivenAScope_WhenItsWindowIsAsked_ThenItIsItsBudgetsWindow(string scope, int seconds)
    {
        // Act
        var window = RenewalLimiter().WindowOf(scope);

        // Assert
        Assert.Equal(TimeSpan.FromSeconds(seconds), window);
    }

    [UnitFact]
    public void GivenAFullTableWithLongerTargetWindows_WhenTheShorterRenewalWindowsEndAndASweepRuns_ThenTheTargetsStillOpenAreKept()
    {
        // Arrange
        var limiter = RenewalLimiter();
        limiter.TryAcquire("login", "someone@example.test");

        for (var index = 1; index < TargetRateLimiter.SweepThreshold; index++)
        {
            limiter.TryAcquire(RateLimitScopes.SessionRenewal, $"{index}");
        }

        _clock.Advance(TimeSpan.FromSeconds(61));

        // Act
        limiter.TryAcquire(RateLimitScopes.SessionRenewal, "a-new-session");
        var allowed = limiter.TryAcquire("login", "someone@example.test");

        // Assert
        Assert.Equal(2, limiter.TrackedTargets);
        Assert.False(allowed);
    }
}
