using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Entities;

public class SubscriptionTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static Subscription Of(SubscriptionStatus status, DateTimeOffset? periodEndsAt,
        SubscriptionSource source = SubscriptionSource.Paddle) => new()
        {
            Source = source,
            Plan = Plan.SyncPlus,
            Period = source == SubscriptionSource.Paddle ? BillingPeriod.Monthly : null,
            Status = status,
            PaddleSubscriptionId = source == SubscriptionSource.Paddle ? "sub_01hv8x29kz0t586xy6zn1a62ny" : null,
            CurrentPeriodEndsAt = periodEndsAt
        };

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active, 10, true)]
    [InlineData(SubscriptionStatus.Active, -10, true)]
    [InlineData(SubscriptionStatus.PastDue, -10, true)]
    [InlineData(SubscriptionStatus.Cancelled, 10, true)]
    [InlineData(SubscriptionStatus.Cancelled, -10, false)]
    [InlineData(SubscriptionStatus.Cancelled, 0, false)]
    [InlineData(SubscriptionStatus.Ended, 10, false)]
    public void GivenAPaidSubscription_WhenAskedWhetherItAcceptsUploads_ThenOnlyActivePastDueAndStillPaidCancelledDo(
        SubscriptionStatus status, int daysToPeriodEnd, bool expected)
    {
        // Arrange
        var subscription = Of(status, s_now.AddDays(daysToPeriodEnd));

        // Act
        var accepts = subscription.AcceptsUploads(s_now);

        // Assert
        Assert.Equal(expected, accepts);
    }

    [UnitFact]
    public void GivenACancelledSubscriptionWithoutAPeriodEnd_WhenAskedWhetherItAcceptsUploads_ThenItDoesNot()
    {
        // Arrange
        var subscription = Of(SubscriptionStatus.Cancelled, null);

        // Act
        var accepts = subscription.AcceptsUploads(s_now);

        // Assert
        Assert.False(accepts);
    }

    [UnitTheory]
    [InlineData(null, true)]
    [InlineData(5, true)]
    [InlineData(-5, false)]
    public void GivenAnActiveGrant_WhenAskedWhetherItAcceptsUploads_ThenItDoesUntilItsEndDate(int? daysToEnd, bool expected)
    {
        // Arrange
        var subscription = Of(SubscriptionStatus.Active, daysToEnd is { } days ? s_now.AddDays(days) : null,
            SubscriptionSource.Grant);

        // Act
        var accepts = subscription.AcceptsUploads(s_now);

        // Assert
        Assert.Equal(expected, accepts);
    }

    [UnitFact]
    public void GivenAPaidSubscription_WhenItEnds_ThenItIsEndedNowItsScheduleIsClearedPaddleIsDueToCancelAndTheVaultIsDated()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        var subscription = Of(SubscriptionStatus.Active, s_now.AddDays(20));
        subscription.ScheduledPlan = Plan.Sync;
        subscription.ScheduledPeriod = BillingPeriod.Monthly;

        // Act
        subscription.End(account, s_now, TimeSpan.FromDays(30));

        // Assert
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.Equal(s_now, subscription.CurrentPeriodEndsAt);
        Assert.Null(subscription.ScheduledPlan);
        Assert.Null(subscription.ScheduledPeriod);
        Assert.True(subscription.PaddleCancelPending);
        Assert.Equal(s_now, subscription.UpdatedAt);
        Assert.Equal(s_now.AddDays(30), account.VaultDeletesAt);
        Assert.False(subscription.AcceptsUploads(s_now));
    }
}
