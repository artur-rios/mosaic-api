using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Billing;

public class PlanCatalogTests
{
    private const long MegaByte = 1024L * 1024;
    private const long GigaByte = 1024L * MegaByte;

    // System Requirements Document §4.9.1 and BR-62, as written there: the plan, its storage and item size, and its
    // monthly and yearly prices in US cents and Brazilian centavos.
    public static TheoryData<Plan, long, long, long, long, long, long> Table => new()
    {
        { Plan.Sync, 1 * GigaByte, 50 * MegaByte, 400, 1990, 4000, 19900 },
        { Plan.SyncPlus, 10 * GigaByte, 200 * MegaByte, 800, 3990, 8000, 39900 },
        { Plan.SyncPro, 100 * GigaByte, 200 * MegaByte, 1500, 7490, 15000, 74900 }
    };

    [UnitTheory]
    [MemberData(nameof(Table))]
    public void GivenAPlan_WhenItsTermsAreRead_ThenTheyAreTheRequirementsFigures(Plan plan, long storageBytes,
        long itemBytes, long monthlyUsdCents, long monthlyBrlCents, long yearlyUsdCents, long yearlyBrlCents)
    {
        // Act
        var terms = PlanCatalog.Of(plan);

        // Assert
        Assert.Equal(plan, terms.Plan);
        Assert.Equal(storageBytes, terms.StorageBytes);
        Assert.Equal(itemBytes, terms.ItemBytes);
        Assert.Equal(new PlanPrice(BillingPeriod.Monthly, monthlyUsdCents, monthlyBrlCents), terms.Price(BillingPeriod.Monthly));
        Assert.Equal(new PlanPrice(BillingPeriod.Yearly, yearlyUsdCents, yearlyBrlCents), terms.Price(BillingPeriod.Yearly));
    }

    [UnitFact]
    public void GivenTheCatalog_WhenItIsListed_ThenEveryPlanIsInItOnceInOrderOfSize()
    {
        // Act
        var plans = PlanCatalog.All.Select(terms => terms.Plan);

        // Assert
        Assert.Equal([Plan.Sync, Plan.SyncPlus, Plan.SyncPro], plans);
        Assert.Equal(Enum.GetValues<Plan>(), plans.Order());
    }

    [UnitFact]
    public void GivenEveryPlan_WhenItsPricesAreListed_ThenTheyAreMonthlyThenYearlyAndAYearIsTenMonths()
    {
        // Act
        var prices = PlanCatalog.All.Select(terms => terms.Prices).ToList();

        // Assert
        Assert.All(prices, list =>
        {
            Assert.Equal([BillingPeriod.Monthly, BillingPeriod.Yearly], list.Select(price => price.Period));
            Assert.Equal(list[0].UsdCents * 10, list[1].UsdCents);
            Assert.Equal(list[0].BrlCents * 10, list[1].BrlCents);
        });
    }
}
