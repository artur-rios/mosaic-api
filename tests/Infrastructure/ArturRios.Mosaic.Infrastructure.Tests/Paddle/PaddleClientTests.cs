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

    private const string SubscriptionId = "sub_01hv8x29kz0t586xy6zn1a62ny";

    [UnitTheory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task GivenPaddleCancelsOrDoesNotKnowTheSubscription_WhenItIsCancelled_ThenItIsCancelledAtOnce(
        HttpStatusCode answer)
    {
        // Arrange
        var handler = new StubHandler(answer, """{"data":{"status":"canceled"}}""");

        // Act
        var cancelled = await Client(handler).CancelSubscriptionAsync(SubscriptionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(cancelled);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri($"https://sandbox-api.paddle.com/subscriptions/{SubscriptionId}/cancel"), request.RequestUri);
        Assert.Equal("""{"effective_from":"immediately"}""", Assert.Single(handler.RequestBodies));
    }

    [UnitTheory]
    [InlineData("canceled", true)]
    [InlineData("active", false)]
    public async Task GivenPaddleRefusesTheCancellation_WhenItIsCancelled_ThenItsStatusSaysWhetherItIsCancelledAlready(
        string status, bool expected)
    {
        // Arrange
        var handler = new StubHandler((request, _) => Task.FromResult(request.Method == HttpMethod.Post
            ? new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"error":{"type":"request_error","code":"subscription_locked"}}""")
            }
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$$"""{"data":{"id":"{{{SubscriptionId}}}","status":"{{{status}}}"}}""")
            }));

        // Act
        var cancelled = await Client(handler).CancelSubscriptionAsync(SubscriptionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expected, cancelled);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Equal(new Uri($"https://sandbox-api.paddle.com/subscriptions/{SubscriptionId}"), handler.Requests[1].RequestUri);
    }

    [UnitTheory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task GivenPaddleCannotBeToldNow_WhenASubscriptionIsCancelled_ThenItIsNot(HttpStatusCode answer)
    {
        // Arrange
        var handler = new StubHandler(answer, """{"error":{"type":"api_error","code":"internal_error"}}""");

        // Act
        var cancelled = await Client(handler).CancelSubscriptionAsync(SubscriptionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.False(cancelled);
    }

    [UnitFact]
    public async Task GivenPaddleUnreachable_WhenASubscriptionIsCancelled_ThenItIsNot()
    {
        // Arrange
        var handler = StubHandler.Throwing(new HttpRequestException("Name or service not known"));

        // Act
        var cancelled = await Client(handler).CancelSubscriptionAsync(SubscriptionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.False(cancelled);
    }

    [UnitFact]
    public async Task GivenAnIdentifierThatIsNotPaddles_WhenASubscriptionIsCancelled_ThenPaddleIsNotAsked()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK);

        // Act
        var cancelled = await Client(handler).CancelSubscriptionAsync("../customers", TestContext.Current.CancellationToken);

        // Assert
        Assert.False(cancelled);
        Assert.Empty(handler.Requests);
    }
}
