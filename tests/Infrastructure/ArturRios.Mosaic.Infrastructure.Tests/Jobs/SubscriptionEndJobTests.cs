using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Jobs;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Jobs;

public class SubscriptionEndJobTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 3, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<ISubscriptionCanceller> _canceller = new();
    private readonly Mock<ISubscriptionEnder> _ender = new();
    private readonly FakeTimeProvider _clock = new(s_now);
    private readonly List<string> _calls = [];

    public SubscriptionEndJobTests()
    {
        _ender.Setup(ender => ender.EndAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => _calls.Add("end"))
            .ReturnsAsync(SubscriptionEndOutcome.Ended);
        _canceller.Setup(canceller => canceller.CancelAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => _calls.Add("cancel"))
            .ReturnsAsync(true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SubscriptionEndJob Job()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAsyncReadOnlyRepository<Subscription, long>>(_subscriptions);
        services.AddSingleton(_canceller.Object);
        services.AddSingleton(_ender.Object);

        return new SubscriptionEndJob(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), _clock,
            NullLogger<SubscriptionEndJob>.Instance);
    }

    private async Task<Account> SubscriptionAsync(SubscriptionStatus status, bool cancelPending,
        DateTimeOffset? periodEndsAt = null, SubscriptionSource source = SubscriptionSource.Paddle)
    {
        var account = Account.Open(Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        await _subscriptions.CreateAsync(new Subscription
        {
            Account = account,
            Source = source,
            Plan = Plan.Sync,
            Status = status,
            PaddleSubscriptionId = source == SubscriptionSource.Paddle ? $"sub_{Guid.NewGuid():N}" : null,
            PaddleCancelPending = cancelPending,
            CurrentPeriodEndsAt = periodEndsAt ?? s_now.AddDays(10)
        }, Token);

        return account;
    }

    [UnitFact]
    public async Task GivenEndedSubscriptionsPaddleHasYetToCancel_WhenTheJobRuns_ThenEachIsCancelledAgain()
    {
        // Arrange
        var first = await SubscriptionAsync(SubscriptionStatus.Ended, cancelPending: true);
        var second = await SubscriptionAsync(SubscriptionStatus.Ended, cancelPending: true);
        var settled = await SubscriptionAsync(SubscriptionStatus.Ended, cancelPending: false);
        var active = await SubscriptionAsync(SubscriptionStatus.Active, cancelPending: false);
        _canceller.Setup(canceller => canceller.CancelAsync(first.PublicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _canceller.Setup(canceller => canceller.CancelAsync(second.PublicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await Job().RunAsync(Token);

        // Assert
        _canceller.Verify(canceller => canceller.CancelAsync(first.PublicId, It.IsAny<CancellationToken>()), Times.Once);
        _canceller.Verify(canceller => canceller.CancelAsync(second.PublicId, It.IsAny<CancellationToken>()), Times.Once);
        _canceller.Verify(canceller => canceller.CancelAsync(settled.PublicId, It.IsAny<CancellationToken>()), Times.Never);
        _canceller.Verify(canceller => canceller.CancelAsync(active.PublicId, It.IsAny<CancellationToken>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenACancellationThatThrows_WhenTheJobRuns_ThenTheOthersAreStillTried()
    {
        // Arrange
        var first = await SubscriptionAsync(SubscriptionStatus.Ended, cancelPending: true);
        var second = await SubscriptionAsync(SubscriptionStatus.Ended, cancelPending: true);
        _canceller.Setup(canceller => canceller.CancelAsync(first.PublicId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database"));
        _canceller.Setup(canceller => canceller.CancelAsync(second.PublicId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await Job().RunAsync(Token);

        // Assert
        _canceller.Verify(canceller => canceller.CancelAsync(second.PublicId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenSubscriptionsPastTheirEndAndOthers_WhenTheJobRuns_ThenOnlyThosePastTheirEndAreEnded()
    {
        // Arrange
        var cancelled = await SubscriptionAsync(SubscriptionStatus.Cancelled, false, s_now.AddHours(-1));
        var atItsEnd = await SubscriptionAsync(SubscriptionStatus.Cancelled, false, s_now);
        var grant = await SubscriptionAsync(SubscriptionStatus.Active, false, s_now.AddDays(-1), SubscriptionSource.Grant);
        var stillPaid = await SubscriptionAsync(SubscriptionStatus.Cancelled, false, s_now.AddSeconds(1));
        var pastDue = await SubscriptionAsync(SubscriptionStatus.PastDue, false, s_now.AddDays(-20));
        var active = await SubscriptionAsync(SubscriptionStatus.Active, false, s_now.AddDays(-2));
        var openGrant = await SubscriptionAsync(SubscriptionStatus.Active, false, s_now.AddDays(3), SubscriptionSource.Grant);
        var ended = await SubscriptionAsync(SubscriptionStatus.Ended, false, s_now.AddDays(-3));

        // Act
        await Job().RunAsync(Token);

        // Assert
        foreach (var due in new[] { cancelled, atItsEnd, grant })
        {
            _ender.Verify(ender => ender.EndAsync(due.PublicId, It.IsAny<CancellationToken>()), Times.Once);
        }

        foreach (var kept in new[] { stillPaid, pastDue, active, openGrant, ended })
        {
            _ender.Verify(ender => ender.EndAsync(kept.PublicId, It.IsAny<CancellationToken>()), Times.Never);
        }
    }

    [UnitFact]
    public async Task GivenAnEndThatThrows_WhenTheJobRuns_ThenTheOthersAreStillEndedAndCancellationsStillTried()
    {
        // Arrange
        var first = await SubscriptionAsync(SubscriptionStatus.Cancelled, false, s_now.AddDays(-1));
        var second = await SubscriptionAsync(SubscriptionStatus.Cancelled, false, s_now.AddDays(-2));
        var pending = await SubscriptionAsync(SubscriptionStatus.Ended, cancelPending: true);
        _ender.Setup(ender => ender.EndAsync(first.PublicId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database"));

        // Act
        await Job().RunAsync(Token);

        // Assert
        _ender.Verify(ender => ender.EndAsync(second.PublicId, It.IsAny<CancellationToken>()), Times.Once);
        _canceller.Verify(canceller => canceller.CancelAsync(pending.PublicId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenASubscriptionToEndAndOneToCancel_WhenTheJobRuns_ThenItEndsBeforeItCancels()
    {
        // Arrange
        await SubscriptionAsync(SubscriptionStatus.Cancelled, false, s_now.AddDays(-1));
        await SubscriptionAsync(SubscriptionStatus.Ended, cancelPending: true);

        // Act
        await Job().RunAsync(Token);

        // Assert
        Assert.Equal(["end", "cancel"], _calls);
    }
}
