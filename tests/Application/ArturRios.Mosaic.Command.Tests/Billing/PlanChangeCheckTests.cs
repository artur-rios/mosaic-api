using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Billing;

public class PlanChangeCheckTests
{
    private const string SubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b1";
    private const long GigaByte = 1024L * 1024 * 1024;

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_renewal = s_now.AddDays(20);

    private static Subscription Paid(Plan plan = Plan.SyncPlus, BillingPeriod period = BillingPeriod.Monthly,
        SubscriptionStatus status = SubscriptionStatus.Active) => new()
        {
            Source = SubscriptionSource.Paid,
            Plan = plan,
            Period = period,
            Status = status,
            ProviderSubscriptionId = SubscriptionId,
            CurrentPeriodEndsAt = s_renewal,
            UpdatedAt = s_now
        };

    private static (AcceptedPlanChange? Change, PlanChangeRefusal? Refusal) Check(Subscription? subscription,
        string? plan, string? period, long storedBytes = 0) =>
        PlanChangeCheck.Check(subscription, storedBytes, plan, period, s_now);

    [UnitFact]
    public void GivenAPaidPlan_WhenABiggerPlanIsChecked_ThenItAppliesAtOnceOnItsSubscription()
    {
        // Act
        var (change, refusal) = Check(Paid(), "SyncPro", "Monthly");

        // Assert
        Assert.Null(refusal);
        Assert.Equal(new AcceptedPlanChange(new PlanChoice(Plan.SyncPlus, BillingPeriod.Monthly),
            new PlanChoice(Plan.SyncPro, BillingPeriod.Monthly), PlanChangeTiming.Now, s_renewal, SubscriptionId),
            change);
    }

    [UnitFact]
    public void GivenAMonthlyPlan_WhenTheSamePlanYearlyIsChecked_ThenItAppliesAtOnce()
    {
        // Act
        var (change, _) = Check(Paid(), "SyncPlus", "Yearly");

        // Assert
        Assert.Equal(PlanChangeTiming.Now, change!.Timing);
    }

    [UnitFact]
    public void GivenASmallerPlanTheDataFits_WhenChecked_ThenItWaitsForTheRenewal()
    {
        // Act
        var (change, refusal) = Check(Paid(), "Sync", "Monthly", storedBytes: GigaByte);

        // Assert
        Assert.Null(refusal);
        Assert.Equal(PlanChangeTiming.Renewal, change!.Timing);
        Assert.Equal(s_renewal, change.Renewal);
    }

    [UnitFact]
    public void GivenAYearlyPlan_WhenABiggerPlanMonthlyIsChecked_ThenItWaitsForTheRenewal()
    {
        // Act
        var (change, _) = Check(Paid(Plan.SyncPlus, BillingPeriod.Yearly), "SyncPro", "Monthly");

        // Assert
        Assert.Equal(PlanChangeTiming.Renewal, change!.Timing);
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

    public static TheoryData<string, Subscription?> Unchangeable => new()
    {
        { "no-paid-subscription", null },
        { "no-paid-subscription", Paid(status: SubscriptionStatus.Ended) },
        { "no-paid-subscription", new Subscription { Source = SubscriptionSource.Paid, Plan = Plan.Sync, Status = SubscriptionStatus.Active } },
        { "no-paid-subscription", new Subscription { Source = SubscriptionSource.Grant, Plan = Plan.SyncPro, Status = SubscriptionStatus.Active, CurrentPeriodEndsAt = s_now.AddDays(-1) } },
        { "grant", new Subscription { Source = SubscriptionSource.Grant, Plan = Plan.SyncPro, Status = SubscriptionStatus.Active } },
        { "subscription-past-due", Paid(status: SubscriptionStatus.PastDue) },
        { "subscription-unpaid", Paid(status: SubscriptionStatus.Unpaid) },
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
}
