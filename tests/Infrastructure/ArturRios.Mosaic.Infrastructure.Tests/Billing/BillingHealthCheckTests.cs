using ArturRios.Billing;
using ArturRios.Mosaic.Infrastructure.Billing;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Billing;

public class BillingHealthCheckTests
{
    [UnitTheory]
    [InlineData(BillingOutcomes.Ok, HealthStatuses.Healthy)]
    [InlineData(BillingOutcomes.Unavailable, HealthStatuses.Unhealthy)]
    [InlineData(BillingOutcomes.Rejected, HealthStatuses.Unhealthy)]
    public async Task GivenTheProvidersAnswer_WhenChecked_ThenItIsHealthyOnlyWhenItListsItsPrices(
        BillingOutcomes outcome, string status)
    {
        // Arrange
        var provider = new Mock<IBillingProvider>();
        provider.Setup(x => x.GetPricesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(outcome switch
        {
            BillingOutcomes.Ok => BillingResult<IReadOnlyList<Price>>.Ok([]),
            BillingOutcomes.Rejected => BillingResult<IReadOnlyList<Price>>.Rejected("unauthorized"),
            _ => BillingResult<IReadOnlyList<Price>>.Unavailable()
        });
        var check = new BillingHealthCheck(provider.Object);

        // Act
        var checkedStatus = await check.CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(status, checkedStatus);
        Assert.Equal("billing", check.Name);
        Assert.False(check.IsRequired);
    }
}
