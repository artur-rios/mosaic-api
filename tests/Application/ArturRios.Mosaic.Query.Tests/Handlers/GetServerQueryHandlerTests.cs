using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class GetServerQueryHandlerTests
{
    private const long MegaByte = 1024L * 1024;
    private const long GigaByte = 1024L * MegaByte;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [UnitFact]
    public async Task GivenPayments_WhenTheServerIsRead_ThenItSaysSoWithEveryPlanItsLimitsAndItsPrices()
    {
        // Arrange
        var handler = new GetServerQueryHandler(new AccountLimits(true, null),
            new PaddleCheckoutSettings("production", "live_0123456789abcdefghijklmnopq"));

        // Act
        var output = await handler.HandleAsync(new GetServerQuery(), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([ServerMessages.ServerRead], output.Messages);
        var server = output.Data!;
        Assert.True(server.PaymentsEnabled);
        Assert.True(server.UsdBeforeTax);
        Assert.Null(server.Limits);
        Assert.Equal(["Sync", "SyncPlus", "SyncPro"], server.Plans.Select(plan => plan.Plan));
        var plus = server.Plans[1];
        Assert.Equal(10 * GigaByte, plus.StorageBytes);
        Assert.Equal(200 * MegaByte, plus.ItemBytes);
        Assert.Equal(["Monthly", "Yearly"], plus.Prices.Select(price => price.Period));
        Assert.Equal([800L, 8000L], plus.Prices.Select(price => price.UsdCents));
        Assert.Equal([3990L, 39900L], plus.Prices.Select(price => price.BrlCents));
        Assert.Equal("production", server.Checkout?.Environment);
        Assert.Equal("live_0123456789abcdefghijklmnopq", server.Checkout?.ClientToken);
    }

    [UnitFact]
    public async Task GivenNoPaymentsAndConfiguredLimits_WhenTheServerIsRead_ThenItHasNoPlansAndGivesItsLimits()
    {
        // Arrange
        var handler = new GetServerQueryHandler(new AccountLimits(false, 5 * GigaByte, 2 * MegaByte),
            PaddleCheckoutSettings.None);

        // Act
        var output = await handler.HandleAsync(new GetServerQuery(), Token);

        // Assert
        Assert.Null(output.Data!.Checkout);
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
        var handler = new GetServerQueryHandler(AccountLimits.Unlimited, PaddleCheckoutSettings.None);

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
