using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Billing;

public class SubscriptionEventsTests
{
    private const string SubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b1";
    private const string OtherSubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b2";
    private const string CustomerId = "c4a1d2e3-0000-4000-8000-0000000000a1";

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_paidAt = s_now.AddDays(-3);
    private static readonly DateTimeOffset s_periodEnd = s_paidAt.AddMonths(1);
    private static readonly TimeSpan s_retention = TimeSpan.FromDays(30);
    private static readonly PlanChoice s_syncPlusMonthly = new(Plan.SyncPlus, BillingPeriod.Monthly);
    private static readonly PlanChoice s_syncMonthly = new(Plan.Sync, BillingPeriod.Monthly);
    private static readonly PlanChoice s_syncProYearly = new(Plan.SyncPro, BillingPeriod.Yearly);

    private readonly Account _account = Account.Open(Guid.NewGuid(), s_now.AddDays(-60));

    private static ProviderSubscriptionEvent Event(DateTimeOffset occurredAt,
        ProviderSubscriptionState state = ProviderSubscriptionState.Active, PlanChoice? choice = null,
        DateTimeOffset? periodEndsAt = null, bool cancelsAtPeriodEnd = false, string subscriptionId = SubscriptionId,
        bool unknownPrice = false) => new(
        occurredAt, subscriptionId, CustomerId, state, unknownPrice ? null : choice ?? s_syncPlusMonthly,
        periodEndsAt ?? s_periodEnd, cancelsAtPeriodEnd);

    private static ProviderSubscriptionEvent Created() => Event(s_paidAt.AddSeconds(5));

    private SubscriptionEventResult Apply(Subscription? current, ProviderSubscriptionEvent subscriptionEvent) =>
        SubscriptionEvents.Apply(_account, current, subscriptionEvent, s_retention, s_now);

    private Subscription Subscribed() => Apply(null, Created()).Subscription!;

    private Subscription Scheduled(PlanChoice choice)
    {
        var subscription = Subscribed();
        subscription.Schedule(choice, s_periodEnd);

        return subscription;
    }

    [UnitFact]
    public void GivenNoSubscription_WhenTheProviderCreatesOne_ThenTheAccountHasItActiveWithThePlanPeriodAndIds()
    {
        // Act
        var result = Apply(null, Created());

        // Assert
        Assert.Equal(SubscriptionEventOutcome.Applied, result.Outcome);
        Assert.True(result.Changed);
        Assert.True(result.IsNew);
        Assert.True(result.Visible);
        var subscription = result.Subscription!;
        Assert.Equal(_account.Id, subscription.AccountId);
        Assert.Equal(SubscriptionSource.Paid, subscription.Source);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Equal(BillingPeriod.Monthly, subscription.Period);
        Assert.Equal(SubscriptionId, subscription.ProviderSubscriptionId);
        Assert.Equal(CustomerId, subscription.ProviderCustomerId);
        Assert.Equal(s_periodEnd, subscription.CurrentPeriodEndsAt);
        Assert.Equal(Created().OccurredAt, subscription.LastEventAt);
        Assert.Equal(s_now, subscription.UpdatedAt);
        Assert.True(subscription.AcceptsUploads(s_now));
    }

    [UnitFact]
    public void GivenAnActiveSubscription_WhenTheSameStateArrivesInFinerTicks_ThenNothingIsAnnounced()
    {
        // Arrange
        var subscription = Subscribed();
        subscription.CurrentPeriodEndsAt = s_periodEnd.AddTicks(-(s_periodEnd.Ticks % TimeSpan.TicksPerMicrosecond));

        // Act
        var result = Apply(subscription, Event(s_now.AddMinutes(-1), periodEndsAt: s_periodEnd.AddTicks(3)));

        // Assert
        Assert.Equal(SubscriptionEventOutcome.Applied, result.Outcome);
        Assert.False(result.Visible);
    }

    [UnitFact]
    public void GivenAnActiveSubscription_WhenTheProviderMovesItToAnotherPlanAndPeriod_ThenThePlanPeriodAndEndFollow()
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        var result = Apply(subscription, Event(s_now.AddMinutes(-1), choice: s_syncProYearly,
            periodEndsAt: s_now.AddYears(1)));

        // Assert
        Assert.Equal(SubscriptionEventOutcome.Applied, result.Outcome);
        Assert.True(result.Visible);
        Assert.False(result.IsNew);
        Assert.Equal(Plan.SyncPro, subscription.Plan);
        Assert.Equal(BillingPeriod.Yearly, subscription.Period);
        Assert.Equal(s_now.AddYears(1), subscription.CurrentPeriodEndsAt);
    }

    [UnitFact]
    public void GivenAnActiveSubscription_WhenItIsSetToCancelAtItsPeriodsEnd_ThenItIsCancelledAndKeepsSyncing()
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        var result = Apply(subscription, Event(s_now.AddMinutes(-1), cancelsAtPeriodEnd: true));

        // Assert
        Assert.Equal(SubscriptionStatus.Cancelled, subscription.Status);
        Assert.True(result.Visible);
        Assert.True(subscription.AcceptsUploads(s_now));
        Assert.True(subscription.AcceptsUploads(s_periodEnd.AddDays(1)));
        Assert.Null(_account.VaultDeletesAt);
    }

    [UnitFact]
    public void GivenACancellationAtThePeriodsEnd_WhenItIsUndone_ThenTheSubscriptionIsActiveAgain()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Event(s_now.AddMinutes(-2), cancelsAtPeriodEnd: true));

        // Act
        Apply(subscription, Event(s_now.AddMinutes(-1)));

        // Assert
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
    }

    [UnitFact]
    public void GivenAnActiveSubscription_WhenARenewalFails_ThenItIsPastDueAndStillAcceptsUploads()
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        Apply(subscription, Event(s_now.AddMinutes(-1), ProviderSubscriptionState.PastDue));

        // Assert
        Assert.Equal(SubscriptionStatus.PastDue, subscription.Status);
        Assert.True(subscription.AcceptsUploads(s_now));
    }

    [UnitFact]
    public void GivenAPastDueSubscription_WhenTheProviderSuspendsIt_ThenItIsUnpaidRefusesUploadsAndDatesNoDeletion()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Event(s_now.AddMinutes(-2), ProviderSubscriptionState.PastDue));

        // Act
        var result = Apply(subscription, Event(s_now.AddMinutes(-1), ProviderSubscriptionState.Unpaid));

        // Assert
        Assert.Equal(SubscriptionEventOutcome.Applied, result.Outcome);
        Assert.True(result.Visible);
        Assert.Equal(SubscriptionStatus.Unpaid, subscription.Status);
        Assert.False(subscription.AcceptsUploads(s_now));
        Assert.False(subscription.IsPastEnd(s_now.AddYears(1)));
        Assert.Null(_account.VaultDeletesAt);
        Assert.Null(Subscription.VaultDeletionDate(_account, subscription, s_now.AddYears(1), s_retention));
    }

    [UnitFact]
    public void GivenAnUnpaidSubscription_WhenItsBillIsPaid_ThenItIsActiveAndAcceptsUploadsAgain()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Event(s_now.AddMinutes(-2), ProviderSubscriptionState.Unpaid));

        // Act
        Apply(subscription, Event(s_now.AddMinutes(-1), periodEndsAt: s_now.AddMonths(1)));

        // Assert
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(s_now.AddMonths(1), subscription.CurrentPeriodEndsAt);
        Assert.True(subscription.AcceptsUploads(s_now));
    }

    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void GivenALiveSubscription_WhenTheProviderCancelsIt_ThenItEndsAtTheEventAndTheVaultIsDatedFromThen(
        bool cancelledForThePeriodsEnd)
    {
        // Arrange
        var subscription = Subscribed();

        if (cancelledForThePeriodsEnd)
        {
            Apply(subscription, Event(s_now.AddMinutes(-2), cancelsAtPeriodEnd: true));
        }

        var occurredAt = s_now.AddMinutes(-1);

        // Act
        var result = Apply(subscription, Event(occurredAt, ProviderSubscriptionState.Canceled));

        // Assert
        Assert.Equal(SubscriptionEventOutcome.Applied, result.Outcome);
        Assert.True(result.Visible);
        Assert.True(result.AccountChanged);
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.Equal(occurredAt, subscription.CurrentPeriodEndsAt);
        Assert.Equal(occurredAt + s_retention, _account.VaultDeletesAt);
        Assert.False(subscription.AcceptsUploads(s_now));
    }

    [UnitFact]
    public void GivenNoSubscription_WhenTheProviderTellsOfOneCancelled_ThenNothingIsCreated()
    {
        // Act
        var result = Apply(null, Event(s_now.AddMinutes(-1), ProviderSubscriptionState.Canceled));

        // Assert
        Assert.Equal(SubscriptionEventOutcome.Ended, result.Outcome);
        Assert.Null(result.Subscription);
        Assert.False(result.Changed);
        Assert.Null(_account.VaultDeletesAt);
    }

    [UnitFact]
    public void GivenAnActiveSubscription_WhenAStateMosaicNeverSellsArrives_ThenNothingChanges()
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        var result = Apply(subscription, Event(s_now.AddMinutes(-1), ProviderSubscriptionState.Other));

        // Assert
        Assert.Equal(SubscriptionEventOutcome.UnknownStatus, result.Outcome);
        Assert.False(result.Changed);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
    }

    [UnitFact]
    public void GivenAPriceTheServerDoesNotKnow_WhenASubscriptionIsCreated_ThenNothingIsCreated()
    {
        // Act
        var result = Apply(null, Event(s_now.AddMinutes(-1), unknownPrice: true));

        // Assert
        Assert.Equal(SubscriptionEventOutcome.UnknownPrice, result.Outcome);
        Assert.Null(result.Subscription);
    }

    [UnitFact]
    public void GivenAPriceTheServerDoesNotKnow_WhenASubscriptionIsUpdated_ThenItKeepsItsPlanAndStatus()
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        var result = Apply(subscription, Event(s_now.AddMinutes(-1), ProviderSubscriptionState.PastDue,
            unknownPrice: true));

        // Assert
        Assert.Equal(SubscriptionEventOutcome.UnknownPrice, result.Outcome);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
    }

    [UnitFact]
    public void GivenANewerEventApplied_WhenAnOlderOneArrives_ThenItIsSkipped()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Event(s_now.AddMinutes(-1), ProviderSubscriptionState.PastDue));

        // Act
        var result = Apply(subscription, Event(s_now.AddMinutes(-2), choice: s_syncProYearly));

        // Assert
        Assert.Equal(SubscriptionEventOutcome.Older, result.Outcome);
        Assert.False(result.Changed);
        Assert.Equal(SubscriptionStatus.PastDue, subscription.Status);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
    }

    [UnitFact]
    public void GivenAnEndedSubscription_WhenALaterEventOfItArrives_ThenItStaysEnded()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Event(s_now.AddMinutes(-2), ProviderSubscriptionState.Canceled));

        // Act
        var result = Apply(subscription, Event(s_now.AddMinutes(-1)));

        // Assert
        Assert.Equal(SubscriptionEventOutcome.Ended, result.Outcome);
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
    }

    [UnitTheory]
    [InlineData(ProviderSubscriptionState.Active)]
    [InlineData(ProviderSubscriptionState.Unpaid)]
    public void GivenALivePaidSubscription_WhenAnotherSubscriptionOfTheAccountArrives_ThenNothingChanges(
        ProviderSubscriptionState state)
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Event(s_now.AddMinutes(-2), state));

        // Act
        var result = Apply(subscription, Event(s_now.AddMinutes(-1), subscriptionId: OtherSubscriptionId,
            choice: s_syncProYearly));

        // Assert
        Assert.Equal(SubscriptionEventOutcome.OtherSubscription, result.Outcome);
        Assert.False(result.Changed);
        Assert.Equal(SubscriptionId, subscription.ProviderSubscriptionId);
    }

    [UnitFact]
    public void GivenAnEndedSubscription_WhenTheAccountSubscribesAgain_ThenTheNewOneReplacesItAndTheVaultIsKept()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Event(s_now.AddDays(-1), ProviderSubscriptionState.Canceled));

        // Act
        var result = Apply(subscription, Event(s_now.AddMinutes(-1), subscriptionId: OtherSubscriptionId,
            choice: s_syncMonthly, periodEndsAt: s_now.AddMonths(1)));

        // Assert
        Assert.Equal(SubscriptionEventOutcome.Applied, result.Outcome);
        Assert.False(result.IsNew);
        Assert.True(result.AccountChanged);
        Assert.Equal(OtherSubscriptionId, subscription.ProviderSubscriptionId);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(Plan.Sync, subscription.Plan);
        Assert.Equal(s_now.AddMonths(1), subscription.CurrentPeriodEndsAt);
        Assert.Null(_account.VaultDeletesAt);
    }

    [UnitFact]
    public void GivenAGrant_WhenTheAccountPays_ThenThePaidSubscriptionReplacesIt()
    {
        // Arrange
        var grant = new Subscription
        {
            AccountId = _account.Id,
            Source = SubscriptionSource.Grant,
            Plan = Plan.Sync,
            Status = SubscriptionStatus.Active
        };

        // Act
        var result = Apply(grant, Created());

        // Assert
        Assert.Equal(SubscriptionEventOutcome.Applied, result.Outcome);
        Assert.Equal(SubscriptionSource.Paid, grant.Source);
        Assert.Equal(Plan.SyncPlus, grant.Plan);
        Assert.Equal(SubscriptionId, grant.ProviderSubscriptionId);
    }

    [UnitFact]
    public void GivenALiveGrant_WhenTheProviderTellsOfAnotherSubscriptionEnding_ThenTheGrantStays()
    {
        // Arrange
        var grant = new Subscription
        {
            AccountId = _account.Id,
            Source = SubscriptionSource.Grant,
            Plan = Plan.Sync,
            Status = SubscriptionStatus.Active
        };

        // Act
        var result = Apply(grant, Event(s_now.AddMinutes(-1), ProviderSubscriptionState.Canceled));

        // Assert
        Assert.Equal(SubscriptionEventOutcome.OtherSubscription, result.Outcome);
        Assert.Equal(SubscriptionSource.Grant, grant.Source);
        Assert.Equal(SubscriptionStatus.Active, grant.Status);
    }

    [UnitFact]
    public void GivenAScheduledDowngrade_WhenTheProviderAppliesIt_ThenTheScheduleIsCleared()
    {
        // Arrange
        var subscription = Scheduled(s_syncMonthly);

        // Act
        var result = Apply(subscription, Event(s_periodEnd, choice: s_syncMonthly, periodEndsAt: s_periodEnd.AddMonths(1)));

        // Assert
        Assert.True(result.Visible);
        Assert.Equal(Plan.Sync, subscription.Plan);
        Assert.Null(subscription.ScheduledChoice);
        Assert.Null(subscription.ScheduledAt);
    }

    [UnitFact]
    public void GivenAScheduledDowngrade_WhenTheProviderUpdatesSomethingElseWithinThePeriod_ThenTheScheduleStays()
    {
        // Arrange
        var subscription = Scheduled(s_syncMonthly);

        // Act
        Apply(subscription, Event(s_now.AddMinutes(-1), ProviderSubscriptionState.PastDue));

        // Assert
        Assert.Equal(s_syncMonthly, subscription.ScheduledChoice);
        Assert.Equal(s_periodEnd, subscription.ScheduledAt);
    }

    [UnitFact]
    public void GivenAScheduledDowngrade_WhenTheProviderMovesTheSubscriptionToAnotherPlan_ThenThatPlanAppliesAndTheScheduleClears()
    {
        // Arrange
        var subscription = Scheduled(s_syncMonthly);

        // Act
        Apply(subscription, Event(s_now.AddMinutes(-1), choice: s_syncProYearly, periodEndsAt: s_now.AddYears(1)));

        // Assert
        Assert.Equal(Plan.SyncPro, subscription.Plan);
        Assert.Null(subscription.ScheduledChoice);
    }

    [UnitFact]
    public void GivenAScheduledDowngrade_WhenTheSubscriptionRenewsWithoutIt_ThenTheScheduleIsCleared()
    {
        // Arrange
        var subscription = Scheduled(s_syncMonthly);

        // Act
        Apply(subscription, Event(s_periodEnd, periodEndsAt: s_periodEnd.AddMonths(1)));

        // Assert
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Null(subscription.ScheduledChoice);
    }

    [UnitFact]
    public void GivenAScheduledDowngrade_WhenTheSubscriptionIsSuspended_ThenTheScheduleIsCleared()
    {
        // Arrange
        var subscription = Scheduled(s_syncMonthly);

        // Act
        Apply(subscription, Event(s_now.AddMinutes(-1), ProviderSubscriptionState.Unpaid));

        // Assert
        Assert.Null(subscription.ScheduledChoice);
    }

    [UnitFact]
    public void GivenAnEndedVault_WhenTheSubscriptionIsActiveAgain_ThenTheDeletionDateIsCleared()
    {
        // Arrange
        var subscription = Subscribed();
        _account.VaultDeletesAt = s_now.AddDays(10);

        // Act
        var result = Apply(subscription, Event(s_now.AddMinutes(-1)));

        // Assert
        Assert.True(result.AccountChanged);
        Assert.Null(_account.VaultDeletesAt);
    }
}
