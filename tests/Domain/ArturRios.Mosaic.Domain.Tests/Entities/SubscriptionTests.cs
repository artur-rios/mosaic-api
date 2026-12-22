using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Entities;

public class SubscriptionTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static Subscription Of(SubscriptionStatus status, DateTimeOffset? periodEndsAt,
        SubscriptionSource source = SubscriptionSource.Paid) => new()
        {
            Source = source,
            Plan = Plan.SyncPlus,
            Period = source == SubscriptionSource.Paid ? BillingPeriod.Monthly : null,
            Status = status,
            ProviderSubscriptionId = source == SubscriptionSource.Paid ? "c4a1d2e3-0000-4000-8000-0000000000b1" : null,
            CurrentPeriodEndsAt = periodEndsAt
        };

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active, 10, true)]
    [InlineData(SubscriptionStatus.Active, -10, true)]
    [InlineData(SubscriptionStatus.PastDue, -10, true)]
    [InlineData(SubscriptionStatus.Cancelled, 10, true)]
    [InlineData(SubscriptionStatus.Cancelled, -10, true)]
    [InlineData(SubscriptionStatus.Unpaid, 10, false)]
    [InlineData(SubscriptionStatus.Ended, 10, false)]
    public void GivenAPaidSubscription_WhenAskedWhetherItAcceptsUploads_ThenAllButUnpaidAndEndedDoUntilTheProviderEndsIt(
        SubscriptionStatus status, int daysToPeriodEnd, bool expected)
    {
        // Arrange
        var subscription = Of(status, s_now.AddDays(daysToPeriodEnd));

        // Act
        var accepts = subscription.AcceptsUploads(s_now);

        // Assert
        Assert.Equal(expected, accepts);
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active, true)]
    [InlineData(SubscriptionStatus.PastDue, true)]
    [InlineData(SubscriptionStatus.Cancelled, true)]
    [InlineData(SubscriptionStatus.Unpaid, true)]
    [InlineData(SubscriptionStatus.Ended, false)]
    public void GivenAPaidSubscription_WhenAskedWhetherItIsLive_ThenAllButEndedAre(SubscriptionStatus status,
        bool expected)
    {
        // Arrange
        var subscription = Of(status, s_now.AddDays(-3));

        // Act
        var live = subscription.IsLivePaid(s_now);

        // Assert
        Assert.Equal(expected, live);
    }

    [UnitFact]
    public void GivenAnActiveGrant_WhenAskedWhetherItIsALivePaidSubscription_ThenItIsNot()
    {
        // Arrange
        var subscription = Of(SubscriptionStatus.Active, null, SubscriptionSource.Grant);

        // Act
        var live = subscription.IsLivePaid(s_now);

        // Assert
        Assert.False(live);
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
    public void GivenASubscription_WhenItEnds_ThenItIsEndedNowItsScheduleIsClearedAndTheVaultIsDated()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        var subscription = Of(SubscriptionStatus.Active, s_now.AddDays(20));
        subscription.ScheduledPlan = Plan.Sync;
        subscription.ScheduledPeriod = BillingPeriod.Monthly;
        subscription.ScheduledAt = s_now.AddDays(20);

        // Act
        subscription.End(account, s_now, TimeSpan.FromDays(30));

        // Assert
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.Equal(s_now, subscription.CurrentPeriodEndsAt);
        Assert.Null(subscription.ScheduledChoice);
        Assert.Null(subscription.ScheduledAt);
        Assert.Equal(s_now, subscription.UpdatedAt);
        Assert.Equal(s_now.AddDays(30), account.VaultDeletesAt);
        Assert.False(subscription.AcceptsUploads(s_now));
    }

    [UnitFact]
    public void GivenASubscription_WhenItEndsAtAnEarlierTime_ThenTheVaultIsDatedFromThatTime()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        var subscription = Of(SubscriptionStatus.PastDue, s_now.AddDays(20));

        // Act
        subscription.End(account, s_now.AddHours(-2), s_now, TimeSpan.FromDays(30));

        // Assert
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.Equal(s_now.AddHours(-2), subscription.CurrentPeriodEndsAt);
        Assert.Equal(s_now, subscription.UpdatedAt);
        Assert.Equal(s_now.AddHours(-2).AddDays(30), account.VaultDeletesAt);
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active, SubscriptionSource.Grant, 0, true)]
    [InlineData(SubscriptionStatus.Active, SubscriptionSource.Grant, -1, true)]
    [InlineData(SubscriptionStatus.Active, SubscriptionSource.Grant, 1, false)]
    [InlineData(SubscriptionStatus.Cancelled, SubscriptionSource.Paid, -10, false)]
    [InlineData(SubscriptionStatus.Active, SubscriptionSource.Paid, -10, false)]
    [InlineData(SubscriptionStatus.PastDue, SubscriptionSource.Paid, -10, false)]
    [InlineData(SubscriptionStatus.Unpaid, SubscriptionSource.Paid, -10, false)]
    [InlineData(SubscriptionStatus.Ended, SubscriptionSource.Paid, -10, false)]
    public void GivenASubscription_WhenAskedWhetherItIsPastItsEnd_ThenOnlyGrantsPastTheirEndAre(
        SubscriptionStatus status, SubscriptionSource source, int secondsToEnd, bool expected)
    {
        // Arrange
        var subscription = Of(status, s_now.AddSeconds(secondsToEnd), source);

        // Act
        var pastEnd = subscription.IsPastEnd(s_now);

        // Assert
        Assert.Equal(expected, pastEnd);
        Assert.Equal(expected ? s_now.AddSeconds(secondsToEnd) : null, subscription.PastEndAt(s_now));
    }

    [UnitFact]
    public void GivenAGrantPastItsEndDate_WhenItIsEndedPastItsEnd_ThenTheVaultIsDatedFromItsEnd()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        var subscription = Of(SubscriptionStatus.Active, s_now.AddDays(-1), SubscriptionSource.Grant);
        var shown = Subscription.VaultDeletionDate(account, subscription, s_now, TimeSpan.FromDays(30));

        // Act
        var ended = subscription.EndPastItsEnd(account, s_now, TimeSpan.FromDays(30));

        // Assert
        Assert.True(ended);
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.Equal(s_now.AddDays(-1), subscription.CurrentPeriodEndsAt);
        Assert.Equal(s_now.AddDays(29), account.VaultDeletesAt);
        Assert.Equal(shown, account.VaultDeletesAt);
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active)]
    [InlineData(SubscriptionStatus.PastDue)]
    [InlineData(SubscriptionStatus.Cancelled)]
    [InlineData(SubscriptionStatus.Unpaid)]
    [InlineData(SubscriptionStatus.Ended)]
    public void GivenAPaidSubscription_WhenItIsEndedPastItsEnd_ThenNothingChanges(SubscriptionStatus status)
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
    public void GivenACancelledPaidSubscription_WhenTheProviderEndedIt_ThenItEndsAtItsPeriodEnd()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        var subscription = Of(SubscriptionStatus.Cancelled, s_now.AddDays(-2));

        // Act
        var ended = subscription.EndAsProviderEnded(account, s_now, TimeSpan.FromDays(30));

        // Assert
        Assert.True(ended);
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.Equal(s_now.AddDays(-2), subscription.CurrentPeriodEndsAt);
        Assert.Equal(s_now.AddDays(28), account.VaultDeletesAt);
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.PastDue)]
    [InlineData(SubscriptionStatus.Unpaid)]
    public void GivenAPastDueOrUnpaidPaidSubscription_WhenTheProviderEndedIt_ThenItEndsNowWithTheFullRetention(
        SubscriptionStatus status)
    {
        // Arrange: suspended for weeks, its period long over.
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-90));
        var subscription = Of(status, s_now.AddDays(-40));

        // Act
        var ended = subscription.EndAsProviderEnded(account, s_now, TimeSpan.FromDays(30));

        // Assert
        Assert.True(ended);
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.Equal(s_now, subscription.CurrentPeriodEndsAt);
        Assert.Equal(s_now.AddDays(30), account.VaultDeletesAt);
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active, SubscriptionSource.Paid)]
    [InlineData(SubscriptionStatus.Ended, SubscriptionSource.Paid)]
    [InlineData(SubscriptionStatus.Active, SubscriptionSource.Grant)]
    [InlineData(SubscriptionStatus.Cancelled, SubscriptionSource.Grant)]
    [InlineData(SubscriptionStatus.Unpaid, SubscriptionSource.Grant)]
    public void GivenASubscriptionThatIsActiveEndedOrAGrant_WhenEndedAsTheProviderEndedIt_ThenNothingChanges(
        SubscriptionStatus status, SubscriptionSource source)
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        var subscription = Of(status, s_now.AddDays(-2), source);

        // Act
        var ended = subscription.EndAsProviderEnded(account, s_now, TimeSpan.FromDays(30));

        // Assert
        Assert.False(ended);
        Assert.Equal(status, subscription.Status);
        Assert.Null(account.VaultDeletesAt);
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
