using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Paddle;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Paddle;

public class PaddleScheduledChangeNoticeTests
{
    private const string SubscriptionId = "sub_01hv8x29kz0t586xy6zn1a62ny";

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 4, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IPaddleClient> _paddle = new();

    private readonly PaddlePrices _prices = new(new Dictionary<string, PlanChoice>
    {
        ["pri_sync_monthly"] = new(Plan.Sync, BillingPeriod.Monthly),
        ["pri_syncplus_monthly"] = new(Plan.SyncPlus, BillingPeriod.Monthly)
    });

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private PaddleScheduledChangeNotice Notice() =>
        new(_subscriptions, _paddle.Object, _prices, new FakeTimeProvider(s_now),
            NullLogger<PaddleScheduledChangeNotice>.Instance);

    private void PaddleAnswers(PaddleUpdateOutcome outcome) =>
        _paddle.Setup(paddle => paddle.ChangeItemsAsync(It.IsAny<PaddleItemsChange>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdate(outcome, s_now));

    private async Task<Subscription> ScheduledAsync()
    {
        var subscription = new Subscription
        {
            Source = SubscriptionSource.Paddle,
            Plan = Plan.SyncPlus,
            Period = BillingPeriod.Monthly,
            Status = SubscriptionStatus.Active,
            PaddleSubscriptionId = SubscriptionId,
            CurrentPeriodEndsAt = s_now.AddDays(2),
            UpdatedAt = s_now
        };
        subscription.Schedule(new PlanChoice(Plan.Sync, BillingPeriod.Monthly), s_now.AddDays(2));
        await _subscriptions.CreateAsync(subscription, Token);

        return subscription;
    }

    [UnitFact]
    public async Task GivenAScheduledDowngrade_WhenPaddleIsTold_ThenItBillsTheSmallerPriceFromTheRenewalAndTheChangeIsMarkedTold()
    {
        // Arrange
        var subscription = await ScheduledAsync();
        PaddleAnswers(PaddleUpdateOutcome.Updated);

        // Act
        var update = await Notice().SendAsync(subscription, Token);

        // Assert
        Assert.Equal(PaddleUpdateOutcome.Updated, update!.Outcome);
        _paddle.Verify(paddle => paddle.ChangeItemsAsync(
            new PaddleItemsChange(SubscriptionId, "pri_sync_monthly", PaddleBilling.DoNotBill),
            It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(s_now, subscription.ScheduledSentAt);
    }

    [UnitTheory]
    [InlineData(PaddleUpdateOutcome.Unavailable, true)]
    [InlineData(PaddleUpdateOutcome.RenewalLocked, true)]
    [InlineData(PaddleUpdateOutcome.PastDue, false)]
    [InlineData(PaddleUpdateOutcome.Refused, false)]
    public async Task GivenPaddleNotTakingIt_WhenTold_ThenOnlyADefiniteRefusalMarksItUntold(PaddleUpdateOutcome outcome,
        bool staysTold)
    {
        // Arrange
        var subscription = await ScheduledAsync();
        PaddleAnswers(outcome);

        // Act
        await Notice().SendAsync(subscription, Token);

        // Assert
        Assert.Equal(staysTold, subscription.ScheduledSentAt is not null);
    }

    [UnitFact]
    public async Task GivenNothingScheduled_WhenTold_ThenPaddleIsNotAsked()
    {
        // Arrange
        var subscription = await ScheduledAsync();
        subscription.ClearSchedule();

        // Act
        var update = await Notice().SendAsync(subscription, Token);

        // Assert
        Assert.Null(update);
        _paddle.VerifyNoOtherCalls();
    }
}
