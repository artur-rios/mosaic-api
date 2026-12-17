using ArturRios.Billing;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Jobs;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Logging;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Jobs;

public class SubscriptionEndJobTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 3, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IBillingProvider> _provider = new();
    private readonly Mock<ISubscriptionEnder> _ender = new();
    private readonly FakeTimeProvider _clock = new(s_now);
    private readonly RecordingLoggerProvider _logs = new();
    private readonly List<string> _calls = [];

    public SubscriptionEndJobTests()
    {
        _ender.Setup(ender => ender.EndAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => _calls.Add("grant"))
            .ReturnsAsync(SubscriptionEndOutcome.Ended);
        _ender.Setup(ender => ender.EndCancelledAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => _calls.Add("cancelled"))
            .ReturnsAsync(SubscriptionEndOutcome.Ended);
        _provider.Setup(provider => provider.GetSubscriptionStateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(BillingResult<SubscriptionCancellationStates>.Ok(SubscriptionCancellationStates.Canceled));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SubscriptionEndJob Job()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAsyncReadOnlyRepository<Subscription, long>>(_subscriptions);
        services.AddSingleton(_ender.Object);

        return new SubscriptionEndJob(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            _provider.Object, _clock, new LoggerFactory([_logs]).CreateLogger<SubscriptionEndJob>());
    }

    private async Task<(Account Account, string? SubscriptionId)> SubscriptionAsync(SubscriptionStatus status,
        DateTimeOffset? periodEndsAt, SubscriptionSource source = SubscriptionSource.Paid)
    {
        var account = Account.Open(Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        var subscriptionId = source == SubscriptionSource.Paid ? Guid.NewGuid().ToString("D") : null;
        await _subscriptions.CreateAsync(new Subscription
        {
            Account = account,
            Source = source,
            Plan = Plan.Sync,
            Status = status,
            ProviderSubscriptionId = subscriptionId,
            CurrentPeriodEndsAt = periodEndsAt
        }, Token);

        return (account, subscriptionId);
    }

    private void StateOf(string subscriptionId, BillingResult<SubscriptionCancellationStates> state) =>
        _provider.Setup(provider => provider.GetSubscriptionStateAsync(subscriptionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(state);

    [UnitFact]
    public async Task GivenGrantsPastTheirEndAndOthers_WhenTheJobRuns_ThenOnlyTheGrantsPastTheirEndAreEnded()
    {
        // Arrange
        var (past, _) = await SubscriptionAsync(SubscriptionStatus.Active, s_now.AddDays(-1), SubscriptionSource.Grant);
        var (atItsEnd, _) = await SubscriptionAsync(SubscriptionStatus.Active, s_now, SubscriptionSource.Grant);
        var (open, _) = await SubscriptionAsync(SubscriptionStatus.Active, s_now.AddDays(3), SubscriptionSource.Grant);
        var (endless, _) = await SubscriptionAsync(SubscriptionStatus.Active, null, SubscriptionSource.Grant);
        var (ended, _) = await SubscriptionAsync(SubscriptionStatus.Ended, s_now.AddDays(-3), SubscriptionSource.Grant);
        var (paid, _) = await SubscriptionAsync(SubscriptionStatus.Active, s_now.AddDays(-2));

        // Act
        await Job().RunAsync(Token);

        // Assert
        foreach (var due in new[] { past, atItsEnd })
        {
            _ender.Verify(ender => ender.EndAsync(due.PublicId, It.IsAny<CancellationToken>()), Times.Once);
        }

        foreach (var kept in new[] { open, endless, ended, paid })
        {
            _ender.Verify(ender => ender.EndAsync(kept.PublicId, It.IsAny<CancellationToken>()), Times.Never);
        }
    }

    [UnitFact]
    public async Task GivenCancelledSubscriptionsADayPastTheirPeriod_WhenTheProviderEndedThem_ThenTheyAreEnded()
    {
        // Arrange
        var (overdue, overdueId) = await SubscriptionAsync(SubscriptionStatus.Cancelled, s_now.AddDays(-2));
        var (undated, _) = await SubscriptionAsync(SubscriptionStatus.Cancelled, null);
        var (withinGrace, _) = await SubscriptionAsync(SubscriptionStatus.Cancelled, s_now.AddHours(-23));
        var (stillPaid, _) = await SubscriptionAsync(SubscriptionStatus.Cancelled, s_now.AddDays(3));
        var (unpaid, _) = await SubscriptionAsync(SubscriptionStatus.Unpaid, s_now.AddDays(-20));
        var (pastDue, _) = await SubscriptionAsync(SubscriptionStatus.PastDue, s_now.AddDays(-20));

        // Act
        await Job().RunAsync(Token);

        // Assert
        foreach (var due in new[] { overdue, undated })
        {
            _ender.Verify(ender => ender.EndCancelledAsync(due.PublicId, It.IsAny<CancellationToken>()), Times.Once);
        }

        foreach (var kept in new[] { withinGrace, stillPaid, unpaid, pastDue })
        {
            _ender.Verify(ender => ender.EndCancelledAsync(kept.PublicId, It.IsAny<CancellationToken>()), Times.Never);
        }

        _provider.Verify(provider => provider.GetSubscriptionStateAsync(overdueId!, It.IsAny<CancellationToken>()),
            Times.Once);
        _provider.Verify(provider => provider.GetSubscriptionStateAsync(It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [UnitTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenACancelledSubscriptionTheProviderStillRunsOrCannotSay_WhenTheJobRuns_ThenItIsLeftAsItIs(
        bool reachable)
    {
        // Arrange
        var (account, subscriptionId) = await SubscriptionAsync(SubscriptionStatus.Cancelled, s_now.AddDays(-2));
        StateOf(subscriptionId!, reachable
            ? BillingResult<SubscriptionCancellationStates>.Ok(SubscriptionCancellationStates.NotCanceled)
            : BillingResult<SubscriptionCancellationStates>.Unavailable());

        // Act
        await Job().RunAsync(Token);

        // Assert
        _ender.Verify(ender => ender.EndCancelledAsync(account.PublicId, It.IsAny<CancellationToken>()), Times.Never);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.All(_logs.Entries, entry =>
        {
            Assert.DoesNotContain(subscriptionId!, entry.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(account.PublicId.ToString(), entry.ToString(), StringComparison.Ordinal);
        });
    }

    [UnitFact]
    public async Task GivenAnEndThatThrows_WhenTheJobRuns_ThenTheOthersAreStillEnded()
    {
        // Arrange
        var (first, _) = await SubscriptionAsync(SubscriptionStatus.Cancelled, s_now.AddDays(-3));
        var (second, _) = await SubscriptionAsync(SubscriptionStatus.Cancelled, s_now.AddDays(-2));
        var (grant, _) = await SubscriptionAsync(SubscriptionStatus.Active, s_now.AddDays(-1), SubscriptionSource.Grant);
        _ender.Setup(ender => ender.EndCancelledAsync(first.PublicId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database"));
        _ender.Setup(ender => ender.EndAsync(grant.PublicId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database"));

        // Act
        await Job().RunAsync(Token);

        // Assert
        _ender.Verify(ender => ender.EndCancelledAsync(second.PublicId, It.IsAny<CancellationToken>()), Times.Once);
        Assert.DoesNotContain(_logs.Entries, entry => entry.ToString().Contains("database", StringComparison.Ordinal));
    }

    [UnitFact]
    public async Task GivenAGrantAndACancellationToEnd_WhenTheJobRuns_ThenTheGrantEndsFirst()
    {
        // Arrange
        await SubscriptionAsync(SubscriptionStatus.Cancelled, s_now.AddDays(-2));
        await SubscriptionAsync(SubscriptionStatus.Active, s_now.AddDays(-1), SubscriptionSource.Grant);

        // Act
        await Job().RunAsync(Token);

        // Assert
        Assert.Equal(["grant", "cancelled"], _calls);
    }
}
