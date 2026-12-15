using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Jobs;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Jobs;

public class SubscriptionEndJobTests
{
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<ISubscriptionCanceller> _canceller = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SubscriptionEndJob Job()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAsyncReadOnlyRepository<Subscription, long>>(_subscriptions);
        services.AddSingleton(_canceller.Object);

        return new SubscriptionEndJob(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<SubscriptionEndJob>.Instance);
    }

    private async Task<Account> SubscriptionAsync(SubscriptionStatus status, bool cancelPending)
    {
        var account = Account.Open(Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        await _subscriptions.CreateAsync(new Subscription
        {
            Account = account,
            Source = SubscriptionSource.Paddle,
            Plan = Plan.Sync,
            Status = status,
            PaddleSubscriptionId = $"sub_{Guid.NewGuid():N}",
            PaddleCancelPending = cancelPending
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
}
