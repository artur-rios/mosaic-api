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

    private const string TransactionId = "txn_01hv8wptq8987qeep44cyrewp9";
    private const string PriceId = "pri_01gsz8x8sawmvhz1pv30nge1ke";
    private static readonly Guid s_accountId = Guid.Parse("4b1f8a6e-0c55-4b8e-9f2a-7d3c1e2a9b10");

    private static string Transaction(string? url, string id = TransactionId) =>
        $$$"""{"data":{"id":"{{{id}}}","status":"draft","checkout":{{{(url is null ? "null" : $"{{\"url\":\"{url}\"}}")}}}},"meta":{"request_id":"r"}}""";

    [UnitFact]
    public async Task GivenAPriceAndAnAccount_WhenACheckoutIsCreated_ThenPaddleIsSentThePriceAndOnlyTheAccountsPublicId()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Created,
            Transaction($"https://mosaic.example/checkout?_ptxn={TransactionId}"));

        // Act
        var checkout = await Client(handler).CreateCheckoutAsync(PriceId, s_accountId, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(checkout);
        Assert.Equal(TransactionId, checkout.TransactionId);
        Assert.Equal(new Uri($"https://mosaic.example/checkout?_ptxn={TransactionId}"), checkout.Url);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri("https://sandbox-api.paddle.com/transactions"), request.RequestUri);
        Assert.Equal(
            $$$"""{"items":[{"price_id":"{{{PriceId}}}","quantity":1}],"custom_data":{"mosaic_account_id":"{{{s_accountId}}}"}}""",
            Assert.Single(handler.RequestBodies));
    }

    [UnitFact]
    public async Task GivenALoopbackCheckoutPage_WhenACheckoutIsCreated_ThenItsPlainHttpAddressIsTaken()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Created,
            Transaction($"http://127.0.0.1:4182/checkout?_ptxn={TransactionId}"));

        // Act
        var checkout = await Client(handler).CreateCheckoutAsync(PriceId, s_accountId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new Uri($"http://127.0.0.1:4182/checkout?_ptxn={TransactionId}"), checkout?.Url);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://mosaic.example/checkout?_ptxn=" + TransactionId)]
    [InlineData("https://user:secret@mosaic.example/checkout?_ptxn=" + TransactionId)]
    [InlineData("https://mosaic.example/checkout")]
    [InlineData("https://mosaic.example/checkout?_ptxn=txn_01hv8wptq8987qeep44cyrewzz")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/checkout?_ptxn=" + TransactionId)]
    public async Task GivenNoUsableCheckoutAddress_WhenACheckoutIsCreated_ThenThereIsNone(string? url)
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Created, Transaction(url));

        // Act
        var checkout = await Client(handler).CreateCheckoutAsync(PriceId, s_accountId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(checkout);
    }

    [UnitTheory]
    [InlineData("txn_short")]
    [InlineData("sub_01hv8wptq8987qeep44cyrewp9")]
    public async Task GivenATransactionIdentifierThatIsNotPaddles_WhenACheckoutIsCreated_ThenThereIsNone(string id)
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Created,
            Transaction($"https://mosaic.example/checkout?_ptxn={id}", id));

        // Act
        var checkout = await Client(handler).CreateCheckoutAsync(PriceId, s_accountId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(checkout);
    }

    [UnitTheory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"type":"request_error","code":"invalid_field"}}""")]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":{"type":"request_error","code":"authentication_malformed"}}""")]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":{"type":"api_error","code":"too_many_requests"}}""")]
    [InlineData(HttpStatusCode.InternalServerError, "")]
    [InlineData(HttpStatusCode.Created, "not json")]
    [InlineData(HttpStatusCode.Created, """{"data":[]}""")]
    public async Task GivenPaddleRefusesOrAnswersOddly_WhenACheckoutIsCreated_ThenThereIsNone(HttpStatusCode answer,
        string body)
    {
        // Arrange
        var handler = new StubHandler(answer, body);

        // Act
        var checkout = await Client(handler).CreateCheckoutAsync(PriceId, s_accountId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(checkout);
    }

    [UnitFact]
    public async Task GivenPaddleUnreachable_WhenACheckoutIsCreated_ThenThereIsNone()
    {
        // Arrange
        var handler = StubHandler.Throwing(new HttpRequestException("Name or service not known"));

        // Act
        var checkout = await Client(handler).CreateCheckoutAsync(PriceId, s_accountId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(checkout);
    }
}
