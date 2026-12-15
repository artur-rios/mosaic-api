using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Billing;

public class SubscriptionGrantsTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan s_retention = TimeSpan.FromDays(30);

    private static Account NewAccount() => new() { Id = 7, PublicId = Guid.NewGuid(), CreatedAt = s_now.AddDays(-90) };

    private static Subscription Paddle(SubscriptionStatus status, DateTimeOffset? periodEndsAt) => new()
    {
        Id = 3,
        AccountId = 7,
        Source = SubscriptionSource.Paddle,
        Plan = Plan.SyncPro,
        Period = BillingPeriod.Yearly,
        Status = status,
        PaysWithPix = true,
        PaddleSubscriptionId = "sub_01hv8x29kz0t586xy6zn1a62ny",
        PaddleCustomerId = "ctm_01hv8x29kz0t586xy6zn1a62ny",
        CurrentPeriodEndsAt = periodEndsAt,
        ScheduledPlan = Plan.Sync,
        ScheduledPeriod = BillingPeriod.Monthly,
        ScheduledAt = periodEndsAt,
        ScheduledSentAt = s_now.AddDays(-1),
        FirstPaidAt = s_now.AddDays(-100),
        FirstTransactionId = "txn_01hv8x29kz0t586xy6zn1a62ny",
        LastEventAt = s_now.AddDays(-2),
        LastPaymentAt = s_now.AddDays(-100),
        UpdatedAt = s_now.AddDays(-2)
    };

    private static Subscription Granted(SubscriptionStatus status, DateTimeOffset? endsAt) => new()
    {
        Id = 3,
        AccountId = 7,
        Source = SubscriptionSource.Grant,
        Plan = Plan.Sync,
        Status = status,
        CurrentPeriodEndsAt = endsAt,
        UpdatedAt = s_now.AddDays(-2)
    };

    private static void AssertGrant(Subscription subscription, Plan plan, DateTimeOffset? endsAt)
    {
        Assert.Equal(SubscriptionSource.Grant, subscription.Source);
        Assert.Equal(plan, subscription.Plan);
        Assert.Null(subscription.Period);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(endsAt, subscription.CurrentPeriodEndsAt);
        Assert.False(subscription.PaysWithPix);
        Assert.Null(subscription.PaddleSubscriptionId);
        Assert.Null(subscription.PaddleCustomerId);
        Assert.Null(subscription.ScheduledPlan);
        Assert.Null(subscription.ScheduledPeriod);
        Assert.Null(subscription.ScheduledAt);
        Assert.Null(subscription.ScheduledSentAt);
        Assert.Null(subscription.FirstPaidAt);
        Assert.Null(subscription.FirstTransactionId);
        Assert.Null(subscription.LastEventAt);
        Assert.Null(subscription.LastPaymentAt);
        Assert.False(subscription.PaddleCancelPending);
        Assert.Equal(s_now, subscription.UpdatedAt);
        Assert.True(subscription.AcceptsUploads(s_now));
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData(40)]
    public void GivenAnAccountWithoutASubscription_WhenGranted_ThenItHasANewActiveGrantUntilTheEndGiven(int? daysToEnd)
    {
        // Arrange
        var account = NewAccount();
        DateTimeOffset? endsAt = daysToEnd is { } days ? s_now.AddDays(days) : null;

        // Act
        var result = SubscriptionGrants.Grant(account, null, Plan.SyncPlus, endsAt, s_now);

        // Assert
        Assert.Equal(GrantOutcome.Granted, result.Outcome);
        Assert.True(result.IsNew);
        Assert.Equal(GrantReplacement.None, result.Replaced);
        Assert.Equal(account.Id, result.Subscription!.AccountId);
        AssertGrant(result.Subscription, Plan.SyncPlus, endsAt);
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active, 20)]
    [InlineData(SubscriptionStatus.Active, -3)]
    [InlineData(SubscriptionStatus.Ended, -3)]
    public void GivenAGrant_WhenGrantedAgain_ThenItsPlanAndEndAreReplacedOnTheSameRow(SubscriptionStatus status,
        int daysToEnd)
    {
        // Arrange
        var account = NewAccount();
        var current = Granted(status, s_now.AddDays(daysToEnd));

        // Act
        var result = SubscriptionGrants.Grant(account, current, Plan.SyncPro, null, s_now);

        // Assert
        Assert.Equal(GrantOutcome.Granted, result.Outcome);
        Assert.False(result.IsNew);
        Assert.Equal(GrantReplacement.Grant, result.Replaced);
        Assert.Same(current, result.Subscription);
        Assert.Equal(3, current.Id);
        AssertGrant(current, Plan.SyncPro, null);
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Ended, -5)]
    [InlineData(SubscriptionStatus.Cancelled, -5)]
    public void GivenAPaidSubscriptionThatNoLongerAcceptsUploads_WhenGranted_ThenTheGrantReplacesIt(
        SubscriptionStatus status, int daysToEnd)
    {
        // Arrange
        var account = NewAccount();
        account.VaultDeletesAt = s_now.AddDays(25);
        var current = Paddle(status, s_now.AddDays(daysToEnd));

        // Act
        var result = SubscriptionGrants.Grant(account, current, Plan.Sync, s_now.AddDays(10), s_now);

        // Assert
        Assert.Equal(GrantOutcome.Granted, result.Outcome);
        Assert.Equal(GrantReplacement.Subscription, result.Replaced);
        Assert.False(result.IsNew);
        AssertGrant(current, Plan.Sync, s_now.AddDays(10));
        Assert.Null(account.VaultDeletesAt);
    }

    [UnitFact]
    public void GivenAnEndedGrantWithTheVaultDated_WhenGranted_ThenTheVaultsDeletionDateIsCleared()
    {
        // Arrange
        var account = NewAccount();
        account.VaultDeletesAt = s_now.AddDays(12);
        var current = Granted(SubscriptionStatus.Ended, s_now.AddDays(-18));

        // Act
        SubscriptionGrants.Grant(account, current, Plan.Sync, null, s_now);

        // Assert
        Assert.Null(account.VaultDeletesAt);
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active, 20)]
    [InlineData(SubscriptionStatus.Active, -20)]
    [InlineData(SubscriptionStatus.PastDue, -20)]
    [InlineData(SubscriptionStatus.Cancelled, 5)]
    public void GivenAPaidSubscriptionThatAcceptsUploads_WhenGranted_ThenItIsRefusedAndNothingChanges(
        SubscriptionStatus status, int daysToEnd)
    {
        // Arrange
        var account = NewAccount();
        var current = Paddle(status, s_now.AddDays(daysToEnd));

        // Act
        var result = SubscriptionGrants.Grant(account, current, Plan.Sync, null, s_now);

        // Assert
        Assert.Equal(GrantOutcome.PaidSubscriptionLive, result.Outcome);
        Assert.Equal(SubscriptionSource.Paddle, current.Source);
        Assert.Equal(status, current.Status);
        Assert.Equal(Plan.SyncPro, current.Plan);
        Assert.Equal(s_now.AddDays(-2), current.UpdatedAt);
    }

    [UnitFact]
    public void GivenAnEndedPaidSubscriptionPaddleIsStillToCancel_WhenGranted_ThenItWaitsForPaddleAndNothingChanges()
    {
        // Arrange
        var account = NewAccount();
        var current = Paddle(SubscriptionStatus.Ended, s_now.AddDays(-1));
        current.PaddleCancelPending = true;

        // Act
        var result = SubscriptionGrants.Grant(account, current, Plan.Sync, null, s_now);

        // Assert
        Assert.Equal(GrantOutcome.PaddleCancelPending, result.Outcome);
        Assert.Equal(SubscriptionSource.Paddle, current.Source);
        Assert.True(current.PaddleCancelPending);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData(20)]
    public void GivenAGrantThatAcceptsUploads_WhenRemoved_ThenItEndsNowAndTheVaultIsDated(int? daysToEnd)
    {
        // Arrange
        var account = NewAccount();
        var current = Granted(SubscriptionStatus.Active, daysToEnd is { } days ? s_now.AddDays(days) : null);

        // Act
        var outcome = SubscriptionGrants.Remove(account, current, s_now, s_retention);

        // Assert
        Assert.Equal(GrantRemovalOutcome.Removed, outcome);
        Assert.Equal(SubscriptionStatus.Ended, current.Status);
        Assert.Equal(s_now, current.CurrentPeriodEndsAt);
        Assert.False(current.PaddleCancelPending);
        Assert.Equal(s_now, current.UpdatedAt);
        Assert.Equal(s_now + s_retention, account.VaultDeletesAt);
        Assert.False(current.AcceptsUploads(s_now));
    }

    [UnitFact]
    public void GivenNoSubscription_WhenTheGrantIsRemoved_ThenThereIsNoGrant()
    {
        // Arrange
        var account = NewAccount();

        // Act
        var outcome = SubscriptionGrants.Remove(account, null, s_now, s_retention);

        // Assert
        Assert.Equal(GrantRemovalOutcome.NoGrant, outcome);
        Assert.Null(account.VaultDeletesAt);
    }

    [UnitTheory]
    [InlineData(SubscriptionSource.Paddle, SubscriptionStatus.Active, 20)]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Ended, -2)]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Active, -2)]
    public void GivenNoGrantThatAcceptsUploads_WhenTheGrantIsRemoved_ThenThereIsNoGrantAndNothingChanges(
        SubscriptionSource source, SubscriptionStatus status, int daysToEnd)
    {
        // Arrange
        var account = NewAccount();
        var current = source == SubscriptionSource.Paddle
            ? Paddle(status, s_now.AddDays(daysToEnd))
            : Granted(status, s_now.AddDays(daysToEnd));

        // Act
        var outcome = SubscriptionGrants.Remove(account, current, s_now, s_retention);

        // Assert
        Assert.Equal(GrantRemovalOutcome.NoGrant, outcome);
        Assert.Equal(status, current.Status);
        Assert.Equal(s_now.AddDays(-2), current.UpdatedAt);
        Assert.Null(account.VaultDeletesAt);
    }
}
