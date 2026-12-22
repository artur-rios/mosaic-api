using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Billing;

public class PlanCatalogTests
{
    private const long MegaByte = 1024L * 1024;
    private const long GigaByte = 1024L * MegaByte;

    // System Requirements Document §4.9.1, as written there: the plan, its storage and its item size. The prices are the
    // payment provider's catalogue's.
    public static TheoryData<Plan, long, long> Table => new()
    {
        { Plan.Sync, 1 * GigaByte, 50 * MegaByte },
        { Plan.SyncPlus, 10 * GigaByte, 200 * MegaByte },
        { Plan.SyncPro, 100 * GigaByte, 200 * MegaByte }
    };

    [UnitTheory]
    [MemberData(nameof(Table))]
    public void GivenAPlan_WhenItsTermsAreRead_ThenTheyAreTheRequirementsFigures(Plan plan, long storageBytes,
        long itemBytes)
    {
        // Act
        var terms = PlanCatalog.Of(plan);

        // Assert
        Assert.Equal(plan, terms.Plan);
        Assert.Equal(storageBytes, terms.StorageBytes);
        Assert.Equal(itemBytes, terms.ItemBytes);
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
}
