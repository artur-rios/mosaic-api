using ArturRios.Mosaic.Infrastructure.Heimdall;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Heimdall;

public class HeimdallHealthCheckTests
{
    [UnitFact]
    public async Task GivenHeimdallsReadiness_WhenChecked_ThenItIsReportedAsAnOptionalCheck()
    {
        // Arrange
        var heimdall = new Mock<IHeimdallClient>();
        heimdall.Setup(client => client.CheckReadinessAsync(It.IsAny<CancellationToken>())).ReturnsAsync(HealthStatuses.Degraded);
        var check = new HeimdallHealthCheck(heimdall.Object);

        // Act
        var status = await check.CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HealthStatuses.Degraded, status);
        Assert.Equal("heimdall", check.Name);
        Assert.False(check.IsRequired);
    }
}
