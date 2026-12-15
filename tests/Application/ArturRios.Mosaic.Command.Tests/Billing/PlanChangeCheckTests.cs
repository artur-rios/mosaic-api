using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Billing;

public class PlanChangeCheckTests
{
    private const string PaddleId = "sub_01hv8x29kz0t586xy6zn1a62ny";
    private const long GigaByte = 1024L * 1024 * 1024;

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_renewal = s_now.AddDays(20);

    private static readonly PaddlePrices s_prices = new(
        (from plan in Enum.GetValues<Plan>()
         from period in Enum.GetValues<BillingPeriod>()
         select new PlanChoice(plan, period))
        .ToDictionary(choice => $"pri_{choice.Plan}_{choice.Period}".ToLowerInvariant()));

    private static Subscription Paid(Plan plan = Plan.SyncPlus, BillingPeriod period = BillingPeriod.Monthly,
        SubscriptionStatus status = SubscriptionStatus.Active, bool pix = false) => new()
        {
            Source = SubscriptionSource.Paddle,
            Plan = plan,
            Period = period,
            Status = status,
            PaysWithPix = pix,
            PaddleSubscriptionId = PaddleId,
            CurrentPeriodEndsAt = s_renewal,
            UpdatedAt = s_now
        };

    private static (AcceptedPlanChange? Change, PlanChangeRefusal? Refusal) Check(Subscription? subscription,
        string? plan, string? period, long storedBytes = 0) =>
        PlanChangeCheck.Check(subscription, storedBytes, plan, period, s_prices, s_now);

    [UnitFact]
    public void GivenACardPaidPlan_WhenABiggerPlanIsChecked_ThenItAppliesAtOnceChargingTheDifference()
    {
        // Act
        var (change, refusal) = Check(Paid(), "SyncPro", "Monthly");

        // Assert
        Assert.Null(refusal);
        Assert.Equal(new PlanChoice(Plan.SyncPro, BillingPeriod.Monthly), change!.Target);
        Assert.Equal(PlanChangeTiming.Now, change.Timing);
        Assert.Equal(new PaddleItemsChange(PaddleId, "pri_syncpro_monthly", PaddleBilling.ProratedImmediately),
            change.Paddle);
    }

    [UnitFact]
    public void GivenAMonthlyPlan_WhenTheSamePlanYearlyIsChecked_ThenItAppliesAtOnce()
    {
        // Act
        var (change, _) = Check(Paid(), "SyncPlus", "Yearly");

        // Assert
        Assert.Equal(PlanChangeTiming.Now, change!.Timing);
        Assert.Equal(PaddleBilling.ProratedImmediately, change.Paddle.Billing);
    }

    [UnitFact]
    public void GivenASmallerPlanTheDataFits_WhenChecked_ThenItWaitsForTheRenewalBillingNothingNow()
    {
        // Act
        var (change, refusal) = Check(Paid(), "Sync", "Monthly", storedBytes: GigaByte);

        // Assert
        Assert.Null(refusal);
        Assert.Equal(PlanChangeTiming.Renewal, change!.Timing);
        Assert.Equal(s_renewal, change.Renewal);
        Assert.Equal(new PaddleItemsChange(PaddleId, "pri_sync_monthly", PaddleBilling.DoNotBill), change.Paddle);
    }

    [UnitFact]
    public void GivenAYearlyPlan_WhenABiggerPlanMonthlyIsChecked_ThenItWaitsForTheRenewalWhichPaddleIsToKeep()
    {
        // Act
        var (change, _) = Check(Paid(Plan.SyncPlus, BillingPeriod.Yearly), "SyncPro", "Monthly");

        // Assert
        Assert.Equal(PlanChangeTiming.Renewal, change!.Timing);
        Assert.Equal(new PaddleItemsChange(PaddleId, "pri_syncpro_monthly", PaddleBilling.DoNotBill, s_renewal),
            change.Paddle);
    }

    [UnitFact]
    public void GivenAPixPaidPlan_WhenABiggerPlanIsChecked_ThenItWaitsForTheRenewal()
    {
        // Act
        var (change, _) = Check(Paid(pix: true), "SyncPro", "Yearly");

        // Assert
        Assert.Equal(PlanChangeTiming.Renewal, change!.Timing);
        Assert.Equal(PaddleBilling.DoNotBill, change.Paddle.Billing);
        Assert.Equal(s_renewal, change.Paddle.NextBilledAt);
    }

    [UnitFact]
    public void GivenDataOverASmallerPlan_WhenItIsChecked_ThenItIsRefusedWithHowMuchToDelete()
    {
        // Act
        var (change, refusal) = Check(Paid(), "Sync", "Yearly", storedBytes: GigaByte + 42);

        // Assert
        Assert.Null(change);
        Assert.Equal(new PlanChangeRefusal(Shared.Messages.SubscriptionMessages.DataTooLarge, "data-too-large",
            GigaByte + 42, GigaByte, 42), refusal);
    }

    [UnitFact]
    public void GivenDataOverASmallerPlan_WhenABiggerPlanIsChecked_ThenTheDataDoesNotMatter()
    {
        // Act
        var (change, _) = Check(Paid(), "SyncPro", "Monthly", storedBytes: 60 * GigaByte);

        // Assert
        Assert.NotNull(change);
    }

    [UnitTheory]
    [InlineData(null, "Monthly")]
    [InlineData("Gold", "Monthly")]
    [InlineData("SyncPro", null)]
    [InlineData("SyncPro", "Weekly")]
    [InlineData("syncpro", "monthly")]
    public void GivenAPlanOrPeriodNotSold_WhenChecked_ThenItIsInvalid(string? plan, string? period)
    {
        // Act
        var (_, refusal) = Check(Paid(), plan, period);

        // Assert
        Assert.Equal("plan-invalid", refusal!.Code);
    }

    [UnitFact]
    public void GivenAPriceNotConfigured_WhenItsPlanIsChecked_ThenItIsInvalid()
    {
        // Arrange
        var prices = new PaddlePrices(new Dictionary<string, PlanChoice>
        {
            ["pri_syncplus_monthly"] = new(Plan.SyncPlus, BillingPeriod.Monthly)
        });

        // Act
        var (_, refusal) = PlanChangeCheck.Check(Paid(), 0, "SyncPro", "Monthly", prices, s_now);

        // Assert
        Assert.Equal("plan-invalid", refusal!.Code);
    }

    public static TheoryData<string, Subscription?> Unchangeable => new()
    {
        { "no-paid-subscription", null },
        { "no-paid-subscription", Paid(status: SubscriptionStatus.Ended) },
        { "no-paid-subscription", new Subscription { Source = SubscriptionSource.Paddle, Plan = Plan.Sync, Status = SubscriptionStatus.Active } },
        { "grant", new Subscription { Source = SubscriptionSource.Grant, Plan = Plan.SyncPro, Status = SubscriptionStatus.Active } },
        { "subscription-past-due", Paid(status: SubscriptionStatus.PastDue) },
        { "subscription-cancelled", Paid(status: SubscriptionStatus.Cancelled) },
        { "plan-current", Paid(Plan.SyncPro) }
    };

    [UnitTheory]
    [MemberData(nameof(Unchangeable))]
    public void GivenASubscriptionThatCannotMoveThere_WhenChecked_ThenItIsRefusedNamingWhy(string code,
        Subscription? subscription)
    {
        // Act
        var (change, refusal) = Check(subscription, "SyncPro", "Monthly");

        // Assert
        Assert.Null(change);
        Assert.Equal(code, refusal!.Code);
    }

    [UnitFact]
    public void GivenAChangeAlreadyScheduled_WhenAnotherIsChecked_ThenItIsRefused()
    {
        // Arrange
        var subscription = Paid();
        subscription.Schedule(new PlanChoice(Plan.Sync, BillingPeriod.Monthly), s_renewal);

        // Act
        var (_, refusal) = Check(subscription, "SyncPro", "Monthly");

        // Assert
        Assert.Equal("change-scheduled", refusal!.Code);
    }

    [UnitTheory]
    [InlineData(false, "pri_sync_monthly")]
    [InlineData(true, "pri_syncplus_monthly")]
    public void GivenAScheduledDowngrade_WhenItsNoticeIsBuilt_ThenPaddleBillsTheNewOrTheCurrentPriceWithNothingNow(
        bool undo, string price)
    {
        // Arrange
        var subscription = Paid();
        subscription.Schedule(new PlanChoice(Plan.Sync, BillingPeriod.Monthly), s_renewal);

        // Act
        var notice = PlanChangeCheck.NoticeOf(subscription, s_prices, undo);

        // Assert
        Assert.Equal(new PaddleItemsChange(PaddleId, price, PaddleBilling.DoNotBill), notice);
    }

    [UnitTheory]
    [InlineData(false, "pri_syncpro_monthly")]
    [InlineData(true, "pri_syncpro_yearly")]
    public void GivenAScheduledPeriodChange_WhenItsNoticeIsBuilt_ThenTheRenewalIsKept(bool undo, string price)
    {
        // Arrange
        var subscription = Paid(Plan.SyncPro, BillingPeriod.Yearly);
        subscription.Schedule(new PlanChoice(Plan.SyncPro, BillingPeriod.Monthly), s_renewal);

        // Act
        var notice = PlanChangeCheck.NoticeOf(subscription, s_prices, undo);

        // Assert
        Assert.Equal(new PaddleItemsChange(PaddleId, price, PaddleBilling.DoNotBill, s_renewal), notice);
    }

    [UnitFact]
    public void GivenNothingScheduled_WhenANoticeIsBuilt_ThenThereIsNone()
    {
        // Act
        var notice = PlanChangeCheck.NoticeOf(Paid(), s_prices);

        // Assert
        Assert.Null(notice);
    }
}
