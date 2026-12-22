using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Billing;

public class PlanChangesTests
{
    [UnitTheory]
    // A longer period applies at once, whatever the plan: the provider starts a new period with the unused time credited.
    [InlineData(Plan.SyncPlus, BillingPeriod.Monthly, Plan.SyncPlus, BillingPeriod.Yearly, PlanChangeTiming.Now)]
    [InlineData(Plan.Sync, BillingPeriod.Monthly, Plan.SyncPro, BillingPeriod.Yearly, PlanChangeTiming.Now)]
    [InlineData(Plan.SyncPlus, BillingPeriod.Monthly, Plan.Sync, BillingPeriod.Yearly, PlanChangeTiming.Now)]
    // A shorter period waits for the renewal, whatever the plan.
    [InlineData(Plan.SyncPlus, BillingPeriod.Yearly, Plan.SyncPlus, BillingPeriod.Monthly, PlanChangeTiming.Renewal)]
    [InlineData(Plan.SyncPlus, BillingPeriod.Yearly, Plan.Sync, BillingPeriod.Monthly, PlanChangeTiming.Renewal)]
    [InlineData(Plan.Sync, BillingPeriod.Yearly, Plan.SyncPro, BillingPeriod.Monthly, PlanChangeTiming.Renewal)]
    // Within a period, a bigger plan applies at once and a smaller one waits for the renewal.
    [InlineData(Plan.Sync, BillingPeriod.Monthly, Plan.SyncPlus, BillingPeriod.Monthly, PlanChangeTiming.Now)]
    [InlineData(Plan.Sync, BillingPeriod.Yearly, Plan.SyncPro, BillingPeriod.Yearly, PlanChangeTiming.Now)]
    [InlineData(Plan.SyncPro, BillingPeriod.Monthly, Plan.Sync, BillingPeriod.Monthly, PlanChangeTiming.Renewal)]
    [InlineData(Plan.SyncPro, BillingPeriod.Yearly, Plan.SyncPlus, BillingPeriod.Yearly, PlanChangeTiming.Renewal)]
    public void GivenAPaidPlan_WhenAChangeIsClassified_ThenItAppliesWhenTheProviderAppliesIt(Plan fromPlan,
        BillingPeriod fromPeriod, Plan toPlan, BillingPeriod toPeriod, PlanChangeTiming expected)
    {
        // Act
        var timing = PlanChanges.TimingOf(new PlanChoice(fromPlan, fromPeriod), new PlanChoice(toPlan, toPeriod));

        // Assert
        Assert.Equal(expected, timing);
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
