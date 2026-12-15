using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class KeepPlanCommandHandlerTests
{
    private const string PaddleId = "sub_01hv8x29kz0t586xy6zn1a62ny";

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IPaddleClient> _paddle = new();
    private readonly Mock<ILiveConnections> _live = new();
    private readonly Mock<ITargetRateLimiter> _limiter = new();
    private readonly FakeTimeProvider _clock = new(s_now);

    private readonly PaddlePrices _prices = new(new Dictionary<string, PlanChoice>
    {
        ["pri_sync_monthly"] = new(Plan.Sync, BillingPeriod.Monthly),
        ["pri_syncplus_monthly"] = new(Plan.SyncPlus, BillingPeriod.Monthly)
    });

    public KeepPlanCommandHandlerTests()
    {
        _limiter.Setup(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        _limiter.Setup(limiter => limiter.WindowOf(RateLimitScopes.PlanChange)).Returns(TimeSpan.FromHours(1));
        _paddle.Setup(paddle => paddle.ChangeItemsAsync(It.IsAny<PaddleItemsChange>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdate(PaddleUpdateOutcome.Updated, s_now));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private KeepPlanCommandHandler CreateHandler(bool payments = true) =>
        new(new AccountLimits(payments, null), _prices, _accounts, _subscriptions, _paddle.Object, _live.Object,
            SubscriptionSettings.Default, _limiter.Object, _clock, NullLogger<KeepPlanCommandHandler>.Instance);

    private async Task<(Account Account, Subscription? Subscription)> AccountAsync(bool scheduled = true,
        bool sent = false, bool subscribed = true)
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        await _accounts.CreateAsync(account, Token);

        if (!subscribed)
        {
            return (account, null);
        }

        var subscription = new Subscription
        {
            AccountId = account.Id,
            Source = SubscriptionSource.Paddle,
            Plan = Plan.SyncPlus,
            Period = BillingPeriod.Monthly,
            Status = SubscriptionStatus.Active,
            PaddleSubscriptionId = PaddleId,
            CurrentPeriodEndsAt = s_now.AddDays(2),
            LastEventAt = s_now.AddDays(-1),
            UpdatedAt = s_now.AddDays(-1)
        };

        if (scheduled)
        {
            subscription.Schedule(new PlanChoice(Plan.Sync, BillingPeriod.Monthly), s_now.AddDays(2));
            subscription.ScheduledSentAt = sent ? s_now.AddHours(-1) : null;
        }

        await _subscriptions.CreateAsync(subscription, Token);

        return (account, subscription);
    }

    private static KeepPlanCommand Command(Account account, DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind };

    [UnitFact]
    public async Task GivenAChangePaddleWasNotToldOf_WhenThePlanIsKept_ThenItIsClearedWithoutPaddle()
    {
        // Arrange
        var (account, subscription) = await AccountAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.PlanKept], output.Messages);
        Assert.Null(subscription!.ScheduledPlan);
        Assert.Null(output.Data!.Subscription!.ScheduledChange);
        _paddle.VerifyNoOtherCalls();
        _limiter.VerifyNoOtherCalls();
        _live.Verify(live => live.SubscriptionChangedAsync(account.PublicId, It.IsAny<SubscriptionView>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenAChangePaddleWasToldOf_WhenThePlanIsKept_ThenPaddleBillsTheCurrentPriceAgainAndTheLastEventMovesUp()
    {
        // Arrange
        var (account, subscription) = await AccountAsync(sent: true);
        var undoneAt = s_now.AddSeconds(3);
        _paddle.Setup(paddle => paddle.ChangeItemsAsync(It.IsAny<PaddleItemsChange>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdate(PaddleUpdateOutcome.Updated, undoneAt));

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        _paddle.Verify(paddle => paddle.ChangeItemsAsync(
            new PaddleItemsChange(PaddleId, "pri_syncplus_monthly", PaddleBilling.DoNotBill),
            It.IsAny<CancellationToken>()), Times.Once);
        Assert.Null(subscription!.ScheduledPlan);
        Assert.Null(subscription.ScheduledSentAt);
        Assert.Equal(undoneAt, subscription.LastEventAt);
    }

    [UnitTheory]
    [InlineData(PaddleUpdateOutcome.Unavailable, "paddle-unavailable")]
    [InlineData(PaddleUpdateOutcome.RenewalLocked, "renewal-in-progress")]
    [InlineData(PaddleUpdateOutcome.PastDue, "subscription-past-due")]
    public async Task GivenPaddleNotUndoingIt_WhenThePlanIsKept_ThenTheChangeStaysScheduled(PaddleUpdateOutcome outcome,
        string code)
    {
        // Arrange
        var (account, subscription) = await AccountAsync(sent: true);
        _paddle.Setup(paddle => paddle.ChangeItemsAsync(It.IsAny<PaddleItemsChange>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdate(outcome, null));

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal(code, output.Data!.Refusal!.Code);
        Assert.Equal(Plan.Sync, subscription!.ScheduledPlan);
        Assert.NotNull(subscription.ScheduledSentAt);
        _live.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAnEarlierLastEvent_WhenPaddleAnswersWithoutATime_ThenTheLastEventStays()
    {
        // Arrange
        var (account, subscription) = await AccountAsync(sent: true);
        _paddle.Setup(paddle => paddle.ChangeItemsAsync(It.IsAny<PaddleItemsChange>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdate(PaddleUpdateOutcome.Updated, null));

        // Act
        await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal(s_now.AddDays(-1), subscription!.LastEventAt);
    }

    [UnitTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenNothingScheduled_WhenThePlanIsKept_ThenTheAnswerIsTheSame(bool subscribed)
    {
        // Arrange
        var (account, _) = await AccountAsync(scheduled: false, subscribed: subscribed);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.PlanKept], output.Messages);
        Assert.Equal(subscribed, output.Data!.Subscription is not null);
        _paddle.VerifyNoOtherCalls();
        _live.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenTheBudgetSpent_WhenAToldChangeIsKept_ThenItIsRateLimited()
    {
        // Arrange
        var (account, _) = await AccountAsync(sent: true);
        _limiter.Setup(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(false);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.IsAssignableFrom<IRateLimitedOutput>(output);
        _paddle.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItKeepsThePlan_ThenItIsRefused()
    {
        // Arrange
        var (account, subscription) = await AccountAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, DeviceKind.Agent), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.AgentDeviceCannotChangePlan], output.Errors);
        Assert.Equal(Plan.Sync, subscription!.ScheduledPlan);
    }
}
