using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Billing;

public class PlanChangesTests
{
    [UnitTheory]
    // Nothing gets smaller: a bigger plan, a longer period, or both, apply at once.
    [InlineData(Plan.Sync, BillingPeriod.Monthly, Plan.SyncPlus, BillingPeriod.Monthly, PlanChangeTiming.Now)]
    [InlineData(Plan.Sync, BillingPeriod.Yearly, Plan.SyncPro, BillingPeriod.Yearly, PlanChangeTiming.Now)]
    [InlineData(Plan.SyncPlus, BillingPeriod.Monthly, Plan.SyncPlus, BillingPeriod.Yearly, PlanChangeTiming.Now)]
    [InlineData(Plan.Sync, BillingPeriod.Monthly, Plan.SyncPro, BillingPeriod.Yearly, PlanChangeTiming.Now)]
    // Anything smaller waits for the renewal: a smaller plan, a shorter period, or a mix.
    [InlineData(Plan.SyncPro, BillingPeriod.Monthly, Plan.Sync, BillingPeriod.Monthly, PlanChangeTiming.Renewal)]
    [InlineData(Plan.SyncPlus, BillingPeriod.Yearly, Plan.SyncPlus, BillingPeriod.Monthly, PlanChangeTiming.Renewal)]
    [InlineData(Plan.SyncPlus, BillingPeriod.Yearly, Plan.Sync, BillingPeriod.Monthly, PlanChangeTiming.Renewal)]
    [InlineData(Plan.SyncPlus, BillingPeriod.Monthly, Plan.Sync, BillingPeriod.Yearly, PlanChangeTiming.Renewal)]
    [InlineData(Plan.Sync, BillingPeriod.Yearly, Plan.SyncPro, BillingPeriod.Monthly, PlanChangeTiming.Renewal)]
    public void GivenACardPaidPlan_WhenAChangeIsClassified_ThenItAppliesAtOnceOnlyWhenNothingGetsSmaller(Plan fromPlan,
        BillingPeriod fromPeriod, Plan toPlan, BillingPeriod toPeriod, PlanChangeTiming expected)
    {
        // Act
        var timing = PlanChanges.TimingOf(new PlanChoice(fromPlan, fromPeriod), new PlanChoice(toPlan, toPeriod),
            paysWithPix: false);

        // Assert
        Assert.Equal(expected, timing);
    }

    [UnitTheory]
    [InlineData(Plan.Sync, BillingPeriod.Monthly, Plan.SyncPlus, BillingPeriod.Monthly)]
    [InlineData(Plan.SyncPlus, BillingPeriod.Monthly, Plan.SyncPlus, BillingPeriod.Yearly)]
    [InlineData(Plan.SyncPro, BillingPeriod.Monthly, Plan.Sync, BillingPeriod.Monthly)]
    public void GivenAPixPaidPlan_WhenAChangeIsClassified_ThenItAlwaysWaitsForTheRenewal(Plan fromPlan,
        BillingPeriod fromPeriod, Plan toPlan, BillingPeriod toPeriod)
    {
        // Act
        var timing = PlanChanges.TimingOf(new PlanChoice(fromPlan, fromPeriod), new PlanChoice(toPlan, toPeriod),
            paysWithPix: true);

        // Assert
        Assert.Equal(PlanChangeTiming.Renewal, timing);
    }

    [UnitTheory]
    [InlineData(Plan.SyncPro, Plan.Sync, true)]
    [InlineData(Plan.SyncPro, Plan.SyncPlus, true)]
    [InlineData(Plan.SyncPlus, Plan.SyncPlus, false)]
    [InlineData(Plan.Sync, Plan.SyncPro, false)]
    public void GivenTwoPlans_WhenAskedWhetherTheChangeShrinksTheStorage_ThenOnlyASmallerQuotaDoes(Plan from, Plan to,
        bool expected)
    {
        // Act
        var shrinks = PlanChanges.ShrinksStorage(from, to);

        // Assert
        Assert.Equal(expected, shrinks);
    }

    [UnitTheory]
    [InlineData(500L, null)]
    [InlineData(1024L * 1024 * 1024, null)]
    [InlineData(1024L * 1024 * 1024 + 1, 1L)]
    [InlineData(3L * 1024 * 1024 * 1024, 2L * 1024 * 1024 * 1024)]
    public void GivenStoredBytes_WhenCheckedAgainstAPlan_ThenTheExcessIsWhatMustBeDeleted(long storedBytes,
        long? expected)
    {
        // Act
        var excess = PlanChanges.ExcessBytes(storedBytes, Plan.Sync);

        // Assert
        Assert.Equal(expected, excess);
    }
}
