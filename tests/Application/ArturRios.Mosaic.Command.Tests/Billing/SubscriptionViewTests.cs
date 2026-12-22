using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Billing;

public class SubscriptionViewTests
{
    private const long GigaByte = 1024L * 1024 * 1024;

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan s_warning = TimeSpan.FromDays(7);

    private static Subscription Scheduled(Plan to, int daysToRenewal)
    {
        var subscription = new Subscription
        {
            Source = SubscriptionSource.Paid,
            Plan = Plan.SyncPlus,
            Period = BillingPeriod.Monthly,
            Status = SubscriptionStatus.Active,
            CurrentPeriodEndsAt = s_now.AddDays(daysToRenewal),
            UpdatedAt = s_now
        };
        subscription.Schedule(new PlanChoice(to, BillingPeriod.Monthly), s_now.AddDays(daysToRenewal));

        return subscription;
    }

    [UnitTheory]
    [InlineData(6, GigaByte + 9, 9L)]
    [InlineData(7, GigaByte + 9, 9L)]
    [InlineData(8, GigaByte + 9, null)]
    [InlineData(6, GigaByte, null)]
    public void GivenAScheduledDowngrade_WhenViewed_ThenWhatToDeleteShowsOnlyWithinTheWarningDays(int days,
        long stored, long? excess)
    {
        // Act
        var view = SubscriptionView.Of(Scheduled(Plan.Sync, days), s_now, stored, s_warning);

        // Assert
        Assert.Equal(excess, view.ScheduledChange!.ExcessBytes);
        Assert.Equal(s_now.AddDays(days), view.ScheduledChange.EffectiveAt);
    }

    [UnitFact]
    public void GivenAScheduledPeriodChangeOnly_WhenViewedOverTheQuota_ThenThereIsNothingToDelete()
    {
        // Arrange
        var subscription = Scheduled(Plan.SyncPlus, 2);

        // Act
        var view = SubscriptionView.Of(subscription, s_now, 200 * GigaByte, s_warning);

        // Assert
        Assert.Null(view.ScheduledChange!.ExcessBytes);
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active, "Active", true)]
    [InlineData(SubscriptionStatus.PastDue, "PastDue", true)]
    [InlineData(SubscriptionStatus.Cancelled, "Cancelled", true)]
    [InlineData(SubscriptionStatus.Unpaid, "Unpaid", false)]
    [InlineData(SubscriptionStatus.Ended, "Ended", false)]
    public void GivenAPaidSubscription_WhenViewed_ThenItsSourceIsPaidAndItsStatusSaysWhetherItUploads(
        SubscriptionStatus status, string shown, bool active)
    {
        // Arrange
        var subscription = new Subscription
        {
            Source = SubscriptionSource.Paid,
            Plan = Plan.SyncPlus,
            Period = BillingPeriod.Monthly,
            Status = status,
            CurrentPeriodEndsAt = s_now.AddDays(-2),
            UpdatedAt = s_now
        };

        // Act
        var view = SubscriptionView.Of(subscription, s_now, 0, s_warning);

        // Assert
        Assert.Equal("Paid", view.Source);
        Assert.Equal(shown, view.Status);
        Assert.Equal(active, view.Active);
    }
}
