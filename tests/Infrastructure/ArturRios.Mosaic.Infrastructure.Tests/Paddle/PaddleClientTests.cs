using System.Net;
using ArturRios.Mosaic.Infrastructure.Paddle;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Paddle;

public class PaddleClientTests
{
    private static PaddleClient Client(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://sandbox-api.paddle.com/") },
            NullLogger<PaddleClient>.Instance);

    [UnitTheory]
    [InlineData(HttpStatusCode.OK, HealthStatuses.Healthy)]
    [InlineData(HttpStatusCode.Unauthorized, HealthStatuses.Unhealthy)]
    [InlineData(HttpStatusCode.InternalServerError, HealthStatuses.Unhealthy)]
    public async Task GivenPaddlesAnswer_WhenAvailabilityIsChecked_ThenItMapsToAHealthStatus(
        HttpStatusCode answer, string expected)
    {
        // Arrange
        var handler = new StubHandler(answer, """{"data":[]}""");

        // Act
        var status = await Client(handler).CheckAvailabilityAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expected, status);
        Assert.Equal(new Uri("https://sandbox-api.paddle.com/event-types"), Assert.Single(handler.Requests).RequestUri);
    }

    [UnitFact]
    public async Task GivenPaddleUnreachable_WhenAvailabilityIsChecked_ThenItIsUnhealthy()
    {
        // Arrange
        var handler = StubHandler.Throwing(new HttpRequestException("Name or service not known"));

        // Act
        var status = await Client(handler).CheckAvailabilityAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HealthStatuses.Unhealthy, status);
    }

    [UnitFact]
    public async Task GivenPaddlesAvailability_WhenCheckedAsHealth_ThenItIsAnOptionalCheck()
    {
        // Arrange
        var paddle = new Mock<IPaddleClient>();
        paddle.Setup(client => client.CheckAvailabilityAsync(It.IsAny<CancellationToken>())).ReturnsAsync(HealthStatuses.Healthy);
        var check = new PaddleHealthCheck(paddle.Object);

        // Act
        var status = await check.CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HealthStatuses.Healthy, status);
        Assert.Equal("paddle", check.Name);
        Assert.False(check.IsRequired);
    }
}
