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

    [UnitTheory]
    [InlineData(SubscriptionStatus.Cancelled, SubscriptionSource.Paddle, -1, true)]
    [InlineData(SubscriptionStatus.Cancelled, SubscriptionSource.Paddle, 0, true)]
    [InlineData(SubscriptionStatus.Cancelled, SubscriptionSource.Paddle, 1, false)]
    [InlineData(SubscriptionStatus.Active, SubscriptionSource.Grant, 0, true)]
    [InlineData(SubscriptionStatus.Active, SubscriptionSource.Grant, 1, false)]
    [InlineData(SubscriptionStatus.Active, SubscriptionSource.Paddle, -10, false)]
    [InlineData(SubscriptionStatus.PastDue, SubscriptionSource.Paddle, -10, false)]
    [InlineData(SubscriptionStatus.Ended, SubscriptionSource.Paddle, -10, false)]
    public void GivenASubscription_WhenAskedWhetherItIsPastItsEnd_ThenOnlyCancelledAndGrantedOnesPastTheirEndAre(
        SubscriptionStatus status, SubscriptionSource source, int secondsToEnd, bool expected)
    {
        // Arrange
        var subscription = Of(status, s_now.AddSeconds(secondsToEnd), source);

        // Act
        var pastEnd = subscription.IsPastEnd(s_now);

        // Assert
        Assert.Equal(expected, pastEnd);
        Assert.Equal(expected ? s_now.AddSeconds(secondsToEnd) : null, subscription.PastEndAt(s_now));
        Assert.Equal(status != SubscriptionStatus.Ended && !expected, subscription.AcceptsUploads(s_now));
    }

    [UnitFact]
    public void GivenACancelledSubscriptionWithoutAPeriodEnd_WhenAskedWhenItEnded_ThenItIsWhenItLastChanged()
    {
        // Arrange
        var subscription = Of(SubscriptionStatus.Cancelled, null);
        subscription.UpdatedAt = s_now.AddDays(-2);

        // Act
        var ended = subscription.PastEndAt(s_now);

        // Assert
        Assert.Equal(s_now.AddDays(-2), ended);
    }

    [UnitFact]
    public void GivenACancelledSubscriptionPastItsPeriod_WhenItIsEndedPastItsEnd_ThenTheVaultIsDatedFromThePeriodEnd()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        var subscription = Of(SubscriptionStatus.Cancelled, s_now.AddHours(-5));
        var shown = Subscription.VaultDeletionDate(account, subscription, s_now, TimeSpan.FromDays(30));

        // Act
        var ended = subscription.EndPastItsEnd(account, s_now, TimeSpan.FromDays(30));

        // Assert
        Assert.True(ended);
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.Equal(s_now.AddHours(-5), subscription.CurrentPeriodEndsAt);
        Assert.False(subscription.PaddleCancelPending);
        Assert.Equal(s_now, subscription.UpdatedAt);
        Assert.Equal(s_now.AddHours(-5).AddDays(30), account.VaultDeletesAt);
        Assert.Equal(shown, account.VaultDeletesAt);
        Assert.Equal(shown, Subscription.VaultDeletionDate(account, subscription, s_now, TimeSpan.FromDays(30)));
    }

    [UnitFact]
    public void GivenAGrantPastItsEndDate_WhenItIsEndedPastItsEnd_ThenItEndsWithNothingForPaddle()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        var subscription = Of(SubscriptionStatus.Active, s_now.AddDays(-1), SubscriptionSource.Grant);

        // Act
        var ended = subscription.EndPastItsEnd(account, s_now, TimeSpan.FromDays(30));

        // Assert
        Assert.True(ended);
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.False(subscription.PaddleCancelPending);
        Assert.Equal(s_now.AddDays(29), account.VaultDeletesAt);
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active)]
    [InlineData(SubscriptionStatus.PastDue)]
    [InlineData(SubscriptionStatus.Ended)]
    public void GivenASubscriptionNotPastItsEnd_WhenItIsEndedPastItsEnd_ThenNothingChanges(SubscriptionStatus status)
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        var subscription = Of(status, s_now.AddDays(-3));

        // Act
        var ended = subscription.EndPastItsEnd(account, s_now, TimeSpan.FromDays(30));

        // Assert
        Assert.False(ended);
        Assert.Equal(status, subscription.Status);
        Assert.Null(account.VaultDeletesAt);
        Assert.Null(Subscription.VaultDeletionDate(account, subscription, s_now, TimeSpan.FromDays(30)));
    }

    [UnitFact]
    public void GivenAnAccountWithADeletionDateAlready_WhenItsSubscriptionEnds_ThenTheDateIsKept()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        account.VaultDeletesAt = s_now.AddDays(5);
        var subscription = Of(SubscriptionStatus.Active, s_now.AddDays(20));

        // Act
        subscription.End(account, s_now, TimeSpan.FromDays(30));

        // Assert
        Assert.Equal(s_now.AddDays(5), account.VaultDeletesAt);
        Assert.Equal(s_now.AddDays(5), Subscription.VaultDeletionDate(account, subscription, s_now, TimeSpan.FromDays(30)));
    }
}
