using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Billing;

public class SubscriptionNotificationsTests
{
    private const string SubscriptionId = "sub_01hv8x29kz0t586xy6zn1a62ny";
    private const string OtherSubscriptionId = "sub_01hv8x29kz0t586xy6zn1a6zzz";
    private const string CustomerId = "ctm_01hv6y1jedq4p1n0yqn5ba3ky4";
    private const string FirstTransactionId = "txn_01hv8wptq8987qeep44cyrewp9";
    private const string SyncPlusMonthly = "pri_syncplus_monthly";
    private const string SyncProYearly = "pri_syncpro_yearly";
    private const string SyncMonthly = "pri_sync_monthly";

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_paidAt = s_now.AddDays(-3);
    private static readonly DateTimeOffset s_periodEnd = s_paidAt.AddMonths(1);
    private static readonly TimeSpan s_retention = TimeSpan.FromDays(30);

    private static readonly IReadOnlyDictionary<string, PlanChoice> s_prices = new Dictionary<string, PlanChoice>
    {
        [SyncMonthly] = new(Plan.Sync, BillingPeriod.Monthly),
        [SyncPlusMonthly] = new(Plan.SyncPlus, BillingPeriod.Monthly),
        [SyncProYearly] = new(Plan.SyncPro, BillingPeriod.Yearly)
    };

    private readonly Account _account = Account.Open(Guid.NewGuid(), s_now.AddDays(-60));

    private static PaddleSubscriptionEvent Created(DateTimeOffset? occurredAt = null) => new(
        occurredAt ?? s_paidAt.AddSeconds(5), SubscriptionId, CustomerId, PaddleStatuses.Active, SyncPlusMonthly,
        s_periodEnd, null, null, null, s_paidAt, FirstTransactionId);

    private static PaddleSubscriptionEvent Updated(DateTimeOffset occurredAt, string status = PaddleStatuses.Active,
        string price = SyncPlusMonthly, DateTimeOffset? periodEndsAt = null, string? scheduledAction = null,
        DateTimeOffset? canceledAt = null, DateTimeOffset? pausedAt = null, string subscriptionId = SubscriptionId) => new(
        occurredAt, subscriptionId, CustomerId, status, price, periodEndsAt ?? s_periodEnd, scheduledAction, canceledAt,
        pausedAt, null, null);

    private static PaddleTransactionEvent Completed(DateTimeOffset billedAt, string origin = "web",
        string method = "card", string transactionId = FirstTransactionId, string price = SyncPlusMonthly,
        string subscriptionId = SubscriptionId) => new(
        billedAt.AddSeconds(1), transactionId, subscriptionId, CustomerId, origin, billedAt, price, billedAt.AddMonths(1),
        method);

    private static PaddleAdjustmentEvent Refund(DateTimeOffset createdAt, string action = "refund", string type = "full",
        string status = "approved", string transactionId = FirstTransactionId) => new(
        createdAt.AddSeconds(1), action, type, status, transactionId, SubscriptionId, createdAt);

    private PaddleEventResult Apply(Subscription? current, PaddleEvent paddleEvent) =>
        SubscriptionNotifications.Apply(_account, current, paddleEvent, s_prices, s_retention, s_now);

    private Subscription Subscribed()
    {
        var result = Apply(null, Created());

        return result.Subscription!;
    }

    [UnitFact]
    public void GivenNoSubscription_WhenPaddleCreatesOne_ThenTheAccountHasItActiveWithThePlanPeriodIdsAndFirstPayment()
    {
        // Act
        var result = Apply(null, Created());

        // Assert
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.True(result.Changed);
        Assert.True(result.IsNew);
        var subscription = result.Subscription!;
        Assert.Equal(_account.Id, subscription.AccountId);
        Assert.Equal(SubscriptionSource.Paddle, subscription.Source);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Equal(BillingPeriod.Monthly, subscription.Period);
        Assert.Equal(SubscriptionId, subscription.PaddleSubscriptionId);
        Assert.Equal(CustomerId, subscription.PaddleCustomerId);
        Assert.Equal(s_periodEnd, subscription.CurrentPeriodEndsAt);
        Assert.Equal(FirstTransactionId, subscription.FirstTransactionId);
        Assert.Equal(s_paidAt, subscription.FirstPaidAt);
        Assert.Equal(Created().OccurredAt, subscription.LastEventAt);
        Assert.Equal(s_now, subscription.UpdatedAt);
        Assert.False(subscription.PaysWithPix);
    }

    [UnitFact]
    public void GivenACreatedSubscription_WhenPaddleActivatesItLater_ThenItIsAppliedWithoutAnythingToAnnounce()
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        var result = Apply(subscription, Updated(s_paidAt.AddSeconds(10)));

        // Assert
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.True(result.Changed);
        Assert.False(result.Visible);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(s_paidAt.AddSeconds(10), subscription.LastEventAt);
    }

    [UnitFact]
    public void GivenASubscriptionReadBackAtMicroseconds_WhenPaddleSendsTheSamePeriodEndInFinerTicks_ThenNothingIsAnnounced()
    {
        // Arrange: PostgreSQL keeps microseconds, so a period end with finer ticks comes back from it truncated.
        var periodEnd = s_periodEnd.AddTicks(1234567);
        var subscription = Apply(null, Updated(s_paidAt.AddSeconds(5), periodEndsAt: periodEnd)).Subscription!;
        subscription.CurrentPeriodEndsAt = periodEnd.AddTicks(-(periodEnd.Ticks % 10));

        // Act
        var result = Apply(subscription, Updated(s_paidAt.AddSeconds(10), periodEndsAt: periodEnd));

        // Assert
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.False(result.Visible);
    }

    [UnitFact]
    public void GivenAnActiveSubscription_WhenPaddleUpdatesItToAnotherPriceAndPeriodEnd_ThenThePlanPeriodAndEndFollow()
    {
        // Arrange
        var subscription = Subscribed();
        var renewedEnd = s_periodEnd.AddYears(1);

        // Act
        var result = Apply(subscription, Updated(s_now.AddMinutes(-1), price: SyncProYearly, periodEndsAt: renewedEnd));

        // Assert
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.Equal(Plan.SyncPro, subscription.Plan);
        Assert.Equal(BillingPeriod.Yearly, subscription.Period);
        Assert.Equal(renewedEnd, subscription.CurrentPeriodEndsAt);
    }

    [UnitFact]
    public void GivenAScheduledDowngrade_WhenPaddleMovesTheSubscriptionToThatPlan_ThenTheScheduleIsCleared()
    {
        // Arrange
        var subscription = Subscribed();
        subscription.ScheduledPlan = Plan.Sync;
        subscription.ScheduledPeriod = BillingPeriod.Monthly;

        // Act
        Apply(subscription, Updated(s_now.AddMinutes(-1), price: SyncMonthly));

        // Assert
        Assert.Equal(Plan.Sync, subscription.Plan);
        Assert.Null(subscription.ScheduledPlan);
        Assert.Null(subscription.ScheduledPeriod);
    }

    [UnitFact]
    public void GivenAScheduledDowngrade_WhenPaddleUpdatesSomethingElse_ThenTheScheduleStays()
    {
        // Arrange
        var subscription = Subscribed();
        subscription.ScheduledPlan = Plan.Sync;
        subscription.ScheduledPeriod = BillingPeriod.Monthly;

        // Act
        Apply(subscription, Updated(s_now.AddMinutes(-1), periodEndsAt: s_periodEnd.AddMonths(1)));

        // Assert
        Assert.Equal(Plan.Sync, subscription.ScheduledPlan);
        Assert.Equal(BillingPeriod.Monthly, subscription.ScheduledPeriod);
    }

    /// <summary>Subscribed to Sync Plus monthly, with Sync monthly scheduled for the renewal and Paddle told of it.</summary>
    private Subscription WithDowngradeSent()
    {
        var subscription = Subscribed();
        subscription.Schedule(new PlanChoice(Plan.Sync, BillingPeriod.Monthly), s_periodEnd);
        subscription.ScheduledSentAt = s_now.AddMinutes(-10);

        return subscription;
    }

    [UnitFact]
    public void GivenADowngradeSentToPaddle_WhenItsNotificationArrivesBeforeTheRenewal_ThenTheCurrentPlanIsKept()
    {
        // Arrange
        var subscription = WithDowngradeSent();

        // Act
        var result = Apply(subscription, Updated(s_now.AddMinutes(-9), price: SyncMonthly));

        // Assert
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Equal(BillingPeriod.Monthly, subscription.Period);
        Assert.Equal(Plan.Sync, subscription.ScheduledPlan);
        Assert.Equal(s_periodEnd, subscription.ScheduledAt);
        Assert.NotNull(subscription.ScheduledSentAt);
        Assert.False(result.Visible);
        Assert.False(result.MissedRenewal);
    }

    [UnitFact]
    public void GivenScheduledAtReadBackAtTheMicrosecond_WhenTheHeldNotificationsPeriodEndHasFinerTicks_ThenItIsStillHeld()
    {
        // Arrange
        var periodEnd = s_periodEnd.AddTicks(7);
        var subscription = WithDowngradeSent();
        // As PostgreSQL gives it back: to the microsecond, the finer ticks gone.
        subscription.ScheduledAt = s_periodEnd;
        subscription.CurrentPeriodEndsAt = s_periodEnd;

        // Act
        Apply(subscription, Updated(s_now.AddMinutes(-9), price: SyncMonthly, periodEndsAt: periodEnd));

        // Assert
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Equal(Plan.Sync, subscription.ScheduledPlan);
    }

    [UnitFact]
    public void GivenADowngradeSentToPaddle_WhenTheRenewalArrivesWithThatPrice_ThenTheSmallerPlanAppliesAndTheScheduleClears()
    {
        // Arrange
        var subscription = WithDowngradeSent();
        Apply(subscription, Updated(s_now.AddMinutes(-9), price: SyncMonthly));

        // Act
        var result = Apply(subscription, Updated(s_periodEnd.AddMinutes(1), price: SyncMonthly,
            periodEndsAt: s_periodEnd.AddMonths(1)));

        // Assert
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.Equal(Plan.Sync, subscription.Plan);
        Assert.Equal(s_periodEnd.AddMonths(1), subscription.CurrentPeriodEndsAt);
        Assert.Null(subscription.ScheduledPlan);
        Assert.Null(subscription.ScheduledPeriod);
        Assert.Null(subscription.ScheduledAt);
        Assert.Null(subscription.ScheduledSentAt);
        Assert.True(result.Visible);
    }

    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void GivenAScheduledChange_WhenTheRenewalArrivesWithTheOldPrice_ThenTheChangeMissedItAndMovesToTheNextOne(
        bool sent)
    {
        // Arrange
        var subscription = Subscribed();
        subscription.Schedule(new PlanChoice(Plan.Sync, BillingPeriod.Monthly), s_periodEnd);
        subscription.ScheduledSentAt = sent ? s_now.AddDays(-1) : null;

        // Act
        var result = Apply(subscription, Updated(s_periodEnd.AddMinutes(1), periodEndsAt: s_periodEnd.AddMonths(1)));

        // Assert
        Assert.True(result.MissedRenewal);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Equal(Plan.Sync, subscription.ScheduledPlan);
        Assert.Equal(BillingPeriod.Monthly, subscription.ScheduledPeriod);
        Assert.Equal(s_periodEnd.AddMonths(1), subscription.ScheduledAt);
        Assert.Null(subscription.ScheduledSentAt);
    }

    [UnitFact]
    public void GivenAScheduledChange_WhenPaddleMovesTheSubscriptionToAnotherPrice_ThenThatPriceAppliesAndTheScheduleClears()
    {
        // Arrange
        var subscription = WithDowngradeSent();

        // Act
        var result = Apply(subscription, Updated(s_now.AddMinutes(-9), price: SyncProYearly));

        // Assert
        Assert.Equal(Plan.SyncPro, subscription.Plan);
        Assert.Equal(BillingPeriod.Yearly, subscription.Period);
        Assert.Null(subscription.ScheduledPlan);
        Assert.Null(subscription.ScheduledAt);
        Assert.False(result.MissedRenewal);
    }

    [UnitFact]
    public void GivenAScheduledChange_WhenPaddleUpdatesTheSubscriptionWithinThePeriod_ThenTheScheduleStaysUnsent()
    {
        // Arrange
        var subscription = Subscribed();
        subscription.Schedule(new PlanChoice(Plan.Sync, BillingPeriod.Monthly), s_periodEnd);

        // Act
        var result = Apply(subscription, Updated(s_now.AddMinutes(-1), PaddleStatuses.PastDue));

        // Assert
        Assert.Equal(SubscriptionStatus.PastDue, subscription.Status);
        Assert.Equal(Plan.Sync, subscription.ScheduledPlan);
        Assert.Equal(s_periodEnd, subscription.ScheduledAt);
        Assert.Null(subscription.ScheduledSentAt);
        Assert.False(result.MissedRenewal);
    }

    [UnitFact]
    public void GivenAnActiveSubscription_WhenItsCancellationIsScheduledForThePeriodsEnd_ThenItIsCancelledUntilThen()
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        var result = Apply(subscription, Updated(s_now.AddMinutes(-1), scheduledAction: "cancel"));

        // Assert
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.Equal(SubscriptionStatus.Cancelled, subscription.Status);
        Assert.Equal(s_periodEnd, subscription.CurrentPeriodEndsAt);
        Assert.True(subscription.AcceptsUploads(s_now));
    }

    [UnitFact]
    public void GivenAScheduledCancellation_WhenItIsWithdrawn_ThenTheSubscriptionIsActiveAgain()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Updated(s_now.AddMinutes(-2), scheduledAction: "cancel"));

        // Act
        Apply(subscription, Updated(s_now.AddMinutes(-1)));

        // Assert
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
    }

    [UnitFact]
    public void GivenAnActiveSubscription_WhenARenewalFails_ThenItIsPastDueAndStillAcceptsUploads()
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        var result = Apply(subscription, Updated(s_now.AddMinutes(-1), PaddleStatuses.PastDue,
            periodEndsAt: s_periodEnd.AddMonths(1)));

        // Assert
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.Equal(SubscriptionStatus.PastDue, subscription.Status);
        Assert.True(subscription.AcceptsUploads(s_now.AddMonths(3)));
    }

    [UnitFact]
    public void GivenAPastDueSubscription_WhenPaddleCancelsIt_ThenItIsCancelledWithItsPaidPeriodEndingAtTheCancellation()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Updated(s_now.AddMinutes(-2), PaddleStatuses.PastDue, periodEndsAt: s_now.AddDays(30)));
        var canceledAt = s_now.AddMinutes(-1);
        subscription.ScheduledPlan = Plan.Sync;

        // Act
        var result = Apply(subscription, Updated(canceledAt, PaddleStatuses.Canceled, canceledAt: canceledAt));

        // Assert
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.Equal(SubscriptionStatus.Cancelled, subscription.Status);
        Assert.Equal(canceledAt, subscription.CurrentPeriodEndsAt);
        Assert.Null(subscription.ScheduledPlan);
        Assert.False(subscription.AcceptsUploads(s_now));
        Assert.False(result.Ended);
    }

    [UnitFact]
    public void GivenAScheduledCancellation_WhenPaddleCancelsAtThePeriodsEnd_ThenThePaidPeriodIsOverAndUploadsStop()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Updated(s_paidAt.AddDays(1), scheduledAction: "cancel"));

        // Act
        Apply(subscription, Updated(s_periodEnd, PaddleStatuses.Canceled, canceledAt: s_periodEnd));

        // Assert
        Assert.Equal(SubscriptionStatus.Cancelled, subscription.Status);
        Assert.Equal(s_periodEnd, subscription.CurrentPeriodEndsAt);
        Assert.False(subscription.AcceptsUploads(s_periodEnd));
    }

    [UnitFact]
    public void GivenAnActiveSubscription_WhenPaddlePausesIt_ThenItIsTreatedAsCancelledAtThePause()
    {
        // Arrange
        var subscription = Subscribed();
        var pausedAt = s_now.AddMinutes(-1);

        // Act
        Apply(subscription, Updated(pausedAt, PaddleStatuses.Paused, pausedAt: pausedAt));

        // Assert
        Assert.Equal(SubscriptionStatus.Cancelled, subscription.Status);
        Assert.Equal(pausedAt, subscription.CurrentPeriodEndsAt);
    }

    [UnitFact]
    public void GivenAnActiveSubscription_WhenAStatusMosaicNeverSellsArrives_ThenNothingChanges()
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        var result = Apply(subscription, Updated(s_now.AddMinutes(-1), "trialing", price: SyncProYearly));

        // Assert
        Assert.Equal(PaddleEventOutcome.UnknownStatus, result.Outcome);
        Assert.False(result.Changed);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
    }

    [UnitFact]
    public void GivenAPriceTheServerDoesNotKnow_WhenASubscriptionIsCreated_ThenNothingIsCreated()
    {
        // Act
        var result = Apply(null, Created() with { PriceId = "pri_unknown" });

        // Assert
        Assert.Equal(PaddleEventOutcome.UnknownPrice, result.Outcome);
        Assert.False(result.Changed);
        Assert.Null(result.Subscription);
    }

    [UnitFact]
    public void GivenAPriceTheServerDoesNotKnow_WhenASubscriptionIsUpdated_ThenItKeepsItsPlanAndStatus()
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        var result = Apply(subscription, Updated(s_now.AddMinutes(-1), PaddleStatuses.PastDue, price: "pri_unknown"));

        // Assert
        Assert.Equal(PaddleEventOutcome.UnknownPrice, result.Outcome);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
    }

    [UnitFact]
    public void GivenANewerEventApplied_WhenAnOlderOneArrives_ThenItIsSkipped()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Updated(s_now.AddMinutes(-1), PaddleStatuses.PastDue));

        // Act
        var result = Apply(subscription, Updated(s_now.AddMinutes(-2), price: SyncProYearly));

        // Assert
        Assert.Equal(PaddleEventOutcome.Older, result.Outcome);
        Assert.False(result.Changed);
        Assert.Equal(SubscriptionStatus.PastDue, subscription.Status);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Equal(s_now.AddMinutes(-1), subscription.LastEventAt);
    }

    [UnitFact]
    public void GivenTheActivationAppliedFirst_WhenTheOlderCreationArrives_ThenOnlyItsFirstPaymentIsMerged()
    {
        // Arrange
        var activated = Apply(null, Updated(s_paidAt.AddSeconds(10), price: SyncProYearly));
        var subscription = activated.Subscription!;

        // Act
        var result = Apply(subscription, Created());

        // Assert
        Assert.Equal(PaddleEventOutcome.Older, result.Outcome);
        Assert.True(result.Changed);
        Assert.False(result.Visible);
        Assert.Equal(Plan.SyncPro, subscription.Plan);
        Assert.Equal(FirstTransactionId, subscription.FirstTransactionId);
        Assert.Equal(s_paidAt, subscription.FirstPaidAt);
    }

    [UnitFact]
    public void GivenAnEndedSubscription_WhenALaterEventOfItArrives_ThenItStaysEnded()
    {
        // Arrange
        var subscription = Subscribed();
        subscription.End(_account, s_now.AddMinutes(-5), s_retention);

        // Act
        var result = Apply(subscription, Updated(s_now.AddMinutes(-1), PaddleStatuses.Canceled,
            canceledAt: s_now.AddMinutes(-1)));

        // Assert
        Assert.Equal(PaddleEventOutcome.Ended, result.Outcome);
        Assert.False(result.Changed);
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
    }

    [UnitFact]
    public void GivenALiveSubscription_WhenAnotherPaddleSubscriptionOfTheAccountArrives_ThenNothingChanges()
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        var result = Apply(subscription, Updated(s_now.AddMinutes(-1), price: SyncProYearly,
            subscriptionId: OtherSubscriptionId));

        // Assert
        Assert.Equal(PaddleEventOutcome.OtherSubscription, result.Outcome);
        Assert.False(result.Changed);
        Assert.Equal(SubscriptionId, subscription.PaddleSubscriptionId);
    }

    [UnitFact]
    public void GivenAnEndedSubscription_WhenTheAccountSubscribesAgain_ThenTheNewOneReplacesItAndTheVaultIsKept()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Completed(s_paidAt, method: "pix"));
        subscription.End(_account, s_now.AddDays(-1), s_retention);

        // Act
        var result = Apply(subscription, new PaddleSubscriptionEvent(s_now.AddMinutes(-1), OtherSubscriptionId,
            CustomerId, PaddleStatuses.Active, SyncProYearly, s_now.AddYears(1), null, null, null, s_now.AddMinutes(-2),
            "txn_01hv8wptq8987qeep44cyrenew0"));

        // Assert
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.True(result.AccountChanged);
        Assert.Equal(OtherSubscriptionId, subscription.PaddleSubscriptionId);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(Plan.SyncPro, subscription.Plan);
        Assert.Equal("txn_01hv8wptq8987qeep44cyrenew0", subscription.FirstTransactionId);
        Assert.Equal(s_now.AddMinutes(-2), subscription.FirstPaidAt);
        Assert.False(subscription.PaysWithPix);
        Assert.False(subscription.PaddleCancelPending);
        Assert.Null(_account.VaultDeletesAt);
    }

    [UnitFact]
    public void GivenAGrant_WhenTheAccountPaysThroughPaddle_ThenThePaidSubscriptionReplacesIt()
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
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.Equal(SubscriptionSource.Paddle, grant.Source);
        Assert.Equal(Plan.SyncPlus, grant.Plan);
        Assert.Equal(SubscriptionId, grant.PaddleSubscriptionId);
    }

    [UnitTheory]
    [InlineData(PaddleStatuses.Canceled)]
    [InlineData(PaddleStatuses.Paused)]
    public void GivenALiveGrant_WhenPaddleTellsOfAnotherSubscriptionStopping_ThenTheGrantStays(string status)
    {
        // Arrange: the paid subscription the grant replaced (UC-77), whose cancellation Paddle tells of afterwards.
        var grant = new Subscription
        {
            AccountId = _account.Id,
            Source = SubscriptionSource.Grant,
            Plan = Plan.Sync,
            Status = SubscriptionStatus.Active,
            CurrentPeriodEndsAt = s_now.AddDays(60)
        };

        // Act
        var result = Apply(grant, Updated(s_now.AddMinutes(-1), status, canceledAt: s_now.AddMinutes(-2),
            pausedAt: s_now.AddMinutes(-2), subscriptionId: OtherSubscriptionId));

        // Assert
        Assert.Equal(PaddleEventOutcome.OtherSubscription, result.Outcome);
        Assert.False(result.Changed);
        Assert.Equal(SubscriptionSource.Grant, grant.Source);
        Assert.Equal(SubscriptionStatus.Active, grant.Status);
        Assert.Null(grant.PaddleSubscriptionId);
    }

    [UnitFact]
    public void GivenNoSubscriptionYet_WhenTheCheckoutsTransactionCompletesFirst_ThenItCreatesAnActiveOneWithItsPayment()
    {
        // Act
        var result = Apply(null, Completed(s_paidAt, method: "pix"));

        // Assert
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.True(result.IsNew);
        var subscription = result.Subscription!;
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Equal(SubscriptionId, subscription.PaddleSubscriptionId);
        Assert.Equal(s_paidAt.AddMonths(1), subscription.CurrentPeriodEndsAt);
        Assert.True(subscription.PaysWithPix);
        Assert.Equal(FirstTransactionId, subscription.FirstTransactionId);
        Assert.Equal(s_paidAt, subscription.FirstPaidAt);
        Assert.Null(subscription.LastEventAt);
    }

    [UnitFact]
    public void GivenATransactionCreatedTheSubscription_WhenTheCreationArrives_ThenItIsAppliedInFull()
    {
        // Arrange
        var subscription = Apply(null, Completed(s_paidAt, method: "pix")).Subscription!;

        // Act
        var result = Apply(subscription, Created());

        // Assert
        Assert.NotEqual(PaddleEventOutcome.Older, result.Outcome);
        Assert.Equal(Created().OccurredAt, subscription.LastEventAt);
        Assert.True(subscription.PaysWithPix);
    }

    [UnitFact]
    public void GivenAPixSubscription_WhenARenewalIsPaidByCard_ThenItNoLongerPaysWithPix()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Completed(s_paidAt, method: "pix"));

        // Act
        var result = Apply(subscription, Completed(s_periodEnd, "subscription_recurring", "card", "txn_renewal"));

        // Assert
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.False(subscription.PaysWithPix);
        Assert.Equal(FirstTransactionId, subscription.FirstTransactionId);
        Assert.Equal(s_paidAt, subscription.FirstPaidAt);
    }

    [UnitFact]
    public void GivenALaterPaymentApplied_WhenAnOlderPaymentArrives_ThenThePaymentMethodIsNotRolledBack()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Completed(s_periodEnd, "subscription_recurring", "pix", "txn_renewal"));

        // Act
        Apply(subscription, Completed(s_paidAt, method: "card"));

        // Assert
        Assert.True(subscription.PaysWithPix);
    }

    [UnitFact]
    public void GivenACancelledSubscription_WhenATransactionCompletes_ThenItsStatusAndPlanAreLeftAlone()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Updated(s_now.AddMinutes(-1), scheduledAction: "cancel"));

        // Act
        Apply(subscription, Completed(s_now.AddMinutes(-30), "subscription_update", "card", "txn_upgrade", SyncProYearly));

        // Assert
        Assert.Equal(SubscriptionStatus.Cancelled, subscription.Status);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
    }

    [UnitFact]
    public void GivenNoSubscriptionAndAnUnknownPrice_WhenATransactionCompletes_ThenNothingIsCreated()
    {
        // Act
        var result = Apply(null, Completed(s_paidAt, price: "pri_unknown"));

        // Assert
        Assert.Equal(PaddleEventOutcome.UnknownPrice, result.Outcome);
        Assert.Null(result.Subscription);
    }

    [UnitFact]
    public void GivenALiveSubscription_WhenAnotherSubscriptionsTransactionCompletes_ThenNothingChanges()
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        var result = Apply(subscription, Completed(s_now.AddMinutes(-1), method: "pix", transactionId: "txn_other",
            subscriptionId: OtherSubscriptionId));

        // Assert
        Assert.Equal(PaddleEventOutcome.OtherSubscription, result.Outcome);
        Assert.False(subscription.PaysWithPix);
    }

    [UnitTheory]
    [InlineData(0)]
    [InlineData(13)]
    [InlineData(14)]
    public void GivenTheFirstPaymentFullyRefundedWithinItsWindow_WhenTheRefundArrives_ThenTheSubscriptionEndsAtOnce(
        int daysAfterPayment)
    {
        // Arrange
        var subscription = Subscribed();
        subscription.ScheduledPlan = Plan.Sync;

        // Act
        var result = Apply(subscription, Refund(s_paidAt.AddDays(daysAfterPayment)));

        // Assert
        Assert.Equal(PaddleEventOutcome.Applied, result.Outcome);
        Assert.True(result.Ended);
        Assert.True(result.AccountChanged);
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.Equal(s_now, subscription.CurrentPeriodEndsAt);
        Assert.Null(subscription.ScheduledPlan);
        Assert.True(subscription.PaddleCancelPending);
        Assert.Equal(s_now + s_retention, _account.VaultDeletesAt);
    }

    [UnitFact]
    public void GivenARefundAskedForAfterTheWindow_WhenItArrives_ThenNothingChanges()
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        var result = Apply(subscription, Refund(s_paidAt.AddDays(14).AddSeconds(1)));

        // Assert
        Assert.Equal(PaddleEventOutcome.RefundIgnored, result.Outcome);
        Assert.False(result.Changed);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
    }

    [UnitTheory]
    [InlineData("refund", "partial", "approved", FirstTransactionId)]
    [InlineData("refund", "full", "pending_approval", FirstTransactionId)]
    [InlineData("refund", "full", "rejected", FirstTransactionId)]
    [InlineData("refund", "full", "approved", "txn_01hv8wptq8987qeep44cyrenew0")]
    [InlineData("credit", "full", "approved", FirstTransactionId)]
    [InlineData("chargeback", "full", "approved", FirstTransactionId)]
    public void GivenAnAdjustmentThatIsNotAFullRefundOfTheFirstPayment_WhenItArrives_ThenNothingChanges(string action,
        string type, string status, string transactionId)
    {
        // Arrange
        var subscription = Subscribed();

        // Act
        var result = Apply(subscription, Refund(s_paidAt.AddDays(1), action, type, status, transactionId));

        // Assert
        Assert.Equal(PaddleEventOutcome.RefundIgnored, result.Outcome);
        Assert.False(result.Ended);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
    }

    [UnitFact]
    public void GivenNoSubscription_WhenARefundArrives_ThenNothingIsCreated()
    {
        // Act
        var result = Apply(null, Refund(s_paidAt.AddDays(1)));

        // Assert
        Assert.Equal(PaddleEventOutcome.UnknownSubscription, result.Outcome);
        Assert.Null(result.Subscription);
    }

    [UnitFact]
    public void GivenAnEndedSubscription_WhenTheRefundIsNotifiedAgainAsUpdated_ThenNothingChanges()
    {
        // Arrange
        var subscription = Subscribed();
        Apply(subscription, Refund(s_paidAt.AddDays(1)));
        _account.VaultDeletesAt = null;

        // Act
        var result = Apply(subscription, Refund(s_paidAt.AddDays(1)) with { OccurredAt = s_now });

        // Assert
        Assert.Equal(PaddleEventOutcome.Ended, result.Outcome);
        Assert.False(result.Ended);
        Assert.Null(_account.VaultDeletesAt);
    }

    [UnitFact]
    public void GivenAnEndedVault_WhenTheSubscriptionIsActiveAgain_ThenTheDeletionDateIsCleared()
    {
        // Arrange
        _account.VaultDeletesAt = s_now.AddDays(20);

        // Act
        var result = Apply(null, Created());

        // Assert
        Assert.True(result.AccountChanged);
        Assert.Null(_account.VaultDeletesAt);
    }
}
