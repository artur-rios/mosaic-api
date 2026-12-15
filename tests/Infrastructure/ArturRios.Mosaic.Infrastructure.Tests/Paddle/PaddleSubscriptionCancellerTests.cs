using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Paddle;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Paddle;

public class PaddleSubscriptionCancellerTests
{
    private const string SubscriptionId = "sub_01hv8x29kz0t586xy6zn1a62ny";

    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IPaddleClient> _paddle = new();
    private readonly Account _account = Account.Open(Guid.NewGuid(), DateTimeOffset.UnixEpoch);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private PaddleSubscriptionCanceller Canceller() =>
        new(_subscriptions, _paddle.Object, NullLogger<PaddleSubscriptionCanceller>.Instance);

    private void PaddleAnswers(bool cancelled) =>
        _paddle.Setup(paddle => paddle.CancelSubscriptionAsync(SubscriptionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(cancelled);

    private async Task<Subscription> SubscriptionAsync(SubscriptionStatus status,
        SubscriptionSource source = SubscriptionSource.Paddle, bool cancelPending = false)
    {
        var subscription = new Subscription
        {
            Account = _account,
            Source = source,
            Plan = Plan.Sync,
            Status = status,
            PaddleSubscriptionId = source == SubscriptionSource.Paddle ? SubscriptionId : null,
            PaddleCancelPending = cancelPending
        };
        await _subscriptions.CreateAsync(subscription, Token);

        return subscription;
    }

    [UnitFact]
    public async Task GivenAnAccountWithoutASubscription_WhenItIsCancelled_ThenThereIsNothingToCancel()
    {
        // Act
        var cancelled = await Canceller().CancelAsync(_account.PublicId, Token);

        // Assert
        Assert.True(cancelled);
        _paddle.VerifyNoOtherCalls();
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active)]
    [InlineData(SubscriptionStatus.PastDue)]
    [InlineData(SubscriptionStatus.Cancelled)]
    public async Task GivenALivePaddleSubscription_WhenItIsCancelled_ThenPaddleCancelsItAtOnce(SubscriptionStatus status)
    {
        // Arrange
        await SubscriptionAsync(status);
        PaddleAnswers(true);

        // Act
        var cancelled = await Canceller().CancelAsync(_account.PublicId, Token);

        // Assert
        Assert.True(cancelled);
        _paddle.Verify(paddle => paddle.CancelSubscriptionAsync(SubscriptionId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenASubscriptionEndedAndPaddleYetToCancelIt_WhenPaddleCancelsIt_ThenNothingIsLeftPending()
    {
        // Arrange
        var subscription = await SubscriptionAsync(SubscriptionStatus.Ended, cancelPending: true);
        PaddleAnswers(true);

        // Act
        var cancelled = await Canceller().CancelAsync(_account.PublicId, Token);

        // Assert
        Assert.True(cancelled);
        Assert.False(subscription.PaddleCancelPending);
        Assert.False(Assert.Single(_subscriptions.Query()).PaddleCancelPending);
    }

    [UnitFact]
    public async Task GivenPaddleCannotBeToldNow_WhenAnEndedSubscriptionIsCancelled_ThenItStaysPendingForTheJob()
    {
        // Arrange
        var subscription = await SubscriptionAsync(SubscriptionStatus.Ended, cancelPending: true);
        PaddleAnswers(false);

        // Act
        var cancelled = await Canceller().CancelAsync(_account.PublicId, Token);

        // Assert
        Assert.False(cancelled);
        Assert.True(subscription.PaddleCancelPending);
    }

    [UnitFact]
    public async Task GivenPaddlesClientThrows_WhenASubscriptionIsCancelled_ThenItIsNotCancelled()
    {
        // Arrange
        await SubscriptionAsync(SubscriptionStatus.Active);
        _paddle.Setup(paddle => paddle.CancelSubscriptionAsync(SubscriptionId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("unreachable"));

        // Act
        var cancelled = await Canceller().CancelAsync(_account.PublicId, Token);

        // Assert
        Assert.False(cancelled);
    }

    [UnitFact]
    public async Task GivenASubscriptionEndedThatPaddleCancelledAlready_WhenItIsCancelled_ThenPaddleIsNotAsked()
    {
        // Arrange
        await SubscriptionAsync(SubscriptionStatus.Ended);

        // Act
        var cancelled = await Canceller().CancelAsync(_account.PublicId, Token);

        // Assert
        Assert.True(cancelled);
        _paddle.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAGrant_WhenItIsCancelled_ThenPaddleIsNotAsked()
    {
        // Arrange
        await SubscriptionAsync(SubscriptionStatus.Active, SubscriptionSource.Grant);

        // Act
        var cancelled = await Canceller().CancelAsync(_account.PublicId, Token);

        // Assert
        Assert.True(cancelled);
        _paddle.VerifyNoOtherCalls();
    }
}
