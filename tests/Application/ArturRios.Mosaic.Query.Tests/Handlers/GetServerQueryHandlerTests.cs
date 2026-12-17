using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class GetServerQueryHandlerTests
{
    private const long MegaByte = 1024L * 1024;
    private const long GigaByte = 1024L * MegaByte;

    private readonly Mock<IPlanPrices> _prices = new(MockBehavior.Strict);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private void PricesAre(params PlanPrice[] prices) =>
        _prices.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(prices);

    private static PlanPrice Price(Plan plan, BillingPeriod period, params PriceAmountView[] amounts) =>
        new(new PlanChoice(plan, period), amounts);

    [UnitFact]
    public async Task GivenPayments_WhenTheServerIsRead_ThenItSaysSoWithEveryPlanItsLimitsAndTheCataloguesPrices()
    {
        // Arrange
        PricesAre(
            Price(Plan.SyncPlus, BillingPeriod.Yearly, new PriceAmountView("BRL", 39900), new PriceAmountView("USD", 8000)),
            Price(Plan.SyncPlus, BillingPeriod.Monthly, new PriceAmountView("BRL", 3990), new PriceAmountView("USD", 800)),
            Price(Plan.Sync, BillingPeriod.Monthly, new PriceAmountView("USD", 300)));
        var handler = new GetServerQueryHandler(new AccountLimits(true, null), _prices.Object);

        // Act
        var output = await handler.HandleAsync(new GetServerQuery(), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([ServerMessages.ServerRead], output.Messages);
        var server = output.Data!;
        Assert.True(server.PaymentsEnabled);
        Assert.Null(server.Limits);
        Assert.Equal(["Sync", "SyncPlus", "SyncPro"], server.Plans.Select(plan => plan.Plan));
        var plus = server.Plans[1];
        Assert.Equal(10 * GigaByte, plus.StorageBytes);
        Assert.Equal(200 * MegaByte, plus.ItemBytes);
        Assert.Equal(["Monthly", "Yearly"], plus.Prices.Select(price => price.Period));
        Assert.Equal(["BRL", "USD"], plus.Prices[0].Amounts.Select(amount => amount.Currency));
        Assert.Equal([3990L, 800L], plus.Prices[0].Amounts.Select(amount => amount.Amount));
        Assert.Equal([39900L, 8000L], plus.Prices[1].Amounts.Select(amount => amount.Amount));
        Assert.Equal(["Monthly"], server.Plans[0].Prices.Select(price => price.Period));
        Assert.Empty(server.Plans[2].Prices);
    }

    [UnitFact]
    public async Task GivenNoPricesTheCatalogueCouldGive_WhenTheServerIsRead_ThenItsPlansAreListedWithoutPrices()
    {
        // Arrange
        PricesAre();
        var handler = new GetServerQueryHandler(new AccountLimits(true, null), _prices.Object);

        // Act
        var output = await handler.HandleAsync(new GetServerQuery(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal(3, output.Data!.Plans.Count);
        Assert.All(output.Data.Plans, plan => Assert.Empty(plan.Prices));
    }

    [UnitFact]
    public async Task GivenNoPaymentsAndConfiguredLimits_WhenTheServerIsRead_ThenItHasNoPlansAndGivesItsLimits()
    {
        // Arrange
        var handler = new GetServerQueryHandler(new AccountLimits(false, 5 * GigaByte, 2 * MegaByte), _prices.Object);

        // Act
        var output = await handler.HandleAsync(new GetServerQuery(), Token);

        // Assert
        var server = output.Data!;
        Assert.False(server.PaymentsEnabled);
        Assert.Empty(server.Plans);
        Assert.NotNull(server.Limits);
        Assert.Equal(5 * GigaByte, server.Limits.QuotaBytes);
        Assert.Equal(2 * MegaByte, server.Limits.ItemBytes);
    }

    [UnitFact]
    public async Task GivenNoPaymentsAndNoLimits_WhenTheServerIsRead_ThenItsLimitsAreNone()
    {
        // Arrange
        var handler = new GetServerQueryHandler(AccountLimits.Unlimited, _prices.Object);

        // Act
        var output = await handler.HandleAsync(new GetServerQuery(), Token);

        // Assert
        var server = output.Data!;
        Assert.False(server.PaymentsEnabled);
        Assert.Empty(server.Plans);
        Assert.NotNull(server.Limits);
        Assert.Null(server.Limits.QuotaBytes);
        Assert.Null(server.Limits.ItemBytes);
    }
}
