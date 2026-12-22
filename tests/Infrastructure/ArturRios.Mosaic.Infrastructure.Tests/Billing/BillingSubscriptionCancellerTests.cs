using ArturRios.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Billing;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Billing;

public class BillingSubscriptionCancellerTests
{
    private const string SubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b1";

    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IBillingProvider> _provider = new();
    private readonly Account _account = Account.Open(Guid.NewGuid(), DateTimeOffset.UnixEpoch);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private BillingSubscriptionCanceller Canceller() =>
        new(_subscriptions, _provider.Object, NullLogger<BillingSubscriptionCanceller>.Instance);

    private void CancelAnswers(BillingResult<bool> answer) =>
        _provider.Setup(provider => provider.CancelSubscriptionAsync(SubscriptionId,
                SubscriptionCancellationTimings.Immediately, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(answer);

    private void StateIs(BillingResult<SubscriptionCancellationStates> state) =>
        _provider.Setup(provider => provider.GetSubscriptionStateAsync(SubscriptionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(state);

    private async Task SubscriptionAsync(SubscriptionStatus status, SubscriptionSource source = SubscriptionSource.Paid) =>
        await _subscriptions.CreateAsync(new Subscription
        {
            Account = _account,
            Source = source,
            Plan = Plan.Sync,
            Status = status,
            ProviderSubscriptionId = source == SubscriptionSource.Paid ? SubscriptionId : null
        }, Token);

    [UnitFact]
    public async Task GivenAnAccountWithoutASubscription_WhenItIsCancelled_ThenThereIsNothingToCancel()
    {
        // Act
        var cancelled = await Canceller().CancelAsync(_account.PublicId, Token);

        // Assert
        Assert.True(cancelled);
        _provider.VerifyNoOtherCalls();
    }

    [UnitTheory]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.Ended)]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Active)]
    public async Task GivenNothingTheProviderBills_WhenItIsCancelled_ThenTheProviderIsNotAsked(SubscriptionSource source,
        SubscriptionStatus status)
    {
        // Arrange
        await SubscriptionAsync(status, source);

        // Act
        var cancelled = await Canceller().CancelAsync(_account.PublicId, Token);

        // Assert
        Assert.True(cancelled);
        _provider.VerifyNoOtherCalls();
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active)]
    [InlineData(SubscriptionStatus.PastDue)]
    [InlineData(SubscriptionStatus.Unpaid)]
    [InlineData(SubscriptionStatus.Cancelled)]
    public async Task GivenAPaidSubscriptionNotEnded_WhenItIsCancelled_ThenTheProviderCancelsItAtOnceOnce(
        SubscriptionStatus status)
    {
        // Arrange
        await SubscriptionAsync(status);
        CancelAnswers(BillingResult<bool>.Ok(true));

        // Act
        var cancelled = await Canceller().CancelAsync(_account.PublicId, Token);

        // Assert
        Assert.True(cancelled);
        _provider.Verify(provider => provider.CancelSubscriptionAsync(SubscriptionId,
            SubscriptionCancellationTimings.Immediately, $"close:{_account.PublicId:D}", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [UnitFact]
    public async Task GivenTheProviderRefusesASubscriptionItEndedAlready_WhenItIsCancelled_ThenItIsCancelled()
    {
        // Arrange
        await SubscriptionAsync(SubscriptionStatus.Cancelled);
        CancelAnswers(BillingResult<bool>.Rejected("subscription-canceled"));
        StateIs(BillingResult<SubscriptionCancellationStates>.Ok(SubscriptionCancellationStates.Canceled));

        // Act
        var cancelled = await Canceller().CancelAsync(_account.PublicId, Token);

        // Assert
        Assert.True(cancelled);
    }

    [UnitTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenTheProviderRefusesASubscriptionStillBilled_WhenItIsCancelled_ThenItIsNot(bool stateRead)
    {
        // Arrange
        await SubscriptionAsync(SubscriptionStatus.Active);
        CancelAnswers(BillingResult<bool>.Rejected("refused"));
        StateIs(stateRead
            ? BillingResult<SubscriptionCancellationStates>.Ok(SubscriptionCancellationStates.NotCanceled)
            : BillingResult<SubscriptionCancellationStates>.Unavailable());

        // Act
        var cancelled = await Canceller().CancelAsync(_account.PublicId, Token);

        // Assert
        Assert.False(cancelled);
    }

    [UnitFact]
    public async Task GivenTheProviderUnreachable_WhenItIsCancelled_ThenItIsNotAndItsStateIsNotAsked()
    {
        // Arrange
        await SubscriptionAsync(SubscriptionStatus.Active);
        CancelAnswers(BillingResult<bool>.Unavailable());

        // Act
        var cancelled = await Canceller().CancelAsync(_account.PublicId, Token);

        // Assert
        Assert.False(cancelled);
        _provider.Verify(provider => provider.GetSubscriptionStateAsync(It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }
}
