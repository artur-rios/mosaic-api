using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Mosaic.Infrastructure.Registration;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using Microsoft.Extensions.DependencyInjection;
using static ArturRios.Mosaic.WebApi.Tests.Support.PaddleNotifications;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     <c>POST /api/subscription/checkout</c> (UC-72 step 2) end to end: the server asks Paddle (a stub) for the plan's
///     transaction with the account's public identifier alone, answers the checkout's address, and, once Paddle's signed
///     notifications of the payment arrive (step 4), refuses another checkout while the subscription is live (AF-04).
/// </summary>
public class SubscriptionControllerCheckoutTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string Route = "/api/subscription/checkout";
    private const string TransactionId = "txn_01hv8wptq8987qeep44cyrewp9";
    private const string CheckoutUrl = "https://mosaic.example/checkout?_ptxn=" + TransactionId;

    private readonly StubHandler _paddle = new(HttpStatusCode.Created,
        $$$"""{"data":{"id":"{{{TransactionId}}}","status":"draft","checkout":{"url":"{{{CheckoutUrl}}}"}},"meta":{"request_id":"r"}}""");

    private WebApiHost<Program> Start(bool payments = true)
    {
        if (payments)
        {
            foreach (var (name, value) in FunctionalFixture.PaymentsOn())
            {
                Env.Set(name, value);
            }
        }

        return StartServer(options => options.ConfigureServices = services =>
            services.AddHttpClient(InfrastructureServiceCollectionExtensions.PaddleClientName)
                .ConfigurePrimaryHttpMessageHandler(() => _paddle));
    }

    private static async Task<(HttpResponseMessage Response, JsonElement Body)> CheckoutAsync(WebApiHost<Program> server,
        string? token, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Route) { Content = JsonContent.Create(body) };

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        var response = await server.Client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);

        return (response, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static async Task NotifyAsync(WebApiHost<Program> server, string eventType, object data)
    {
        var now = DateTimeOffset.UtcNow;
        var response = await PostAsync(server, Envelope(eventType, data, now.AddSeconds(-1)), now, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenAnAccountWithoutAPlan_WhenItChecksOutAndPays_ThenPaddleGotOnlyItsPublicIdAndAnotherCheckoutIsRefused()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var (response, body) = await CheckoutAsync(server, device.Access.Token, new { plan = "SyncPlus", period = "Monthly" });

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = body.GetProperty("data");
        Assert.Equal(TransactionId, data.GetProperty("transactionId").GetString());
        Assert.Equal(CheckoutUrl, data.GetProperty("checkoutUrl").GetString());
        Assert.Equal(["POST /transactions"], _paddle.Calls);
        Assert.Equal($"Bearer {FunctionalFixture.PaddleApiKey}", _paddle.LastAuthorization);
        Assert.Equal(
            $$$"""{"items":[{"price_id":"{{{SyncPlusMonthly}}}","quantity":1}],"custom_data":{"mosaic_account_id":"{{{device.AccountId}}}"}}""",
            _paddle.LastBody);

        // Paddle's notifications of the payment carry the custom data the transaction had (step 4).
        var subscriptionId = NewId("sub");
        var paidAt = DateTimeOffset.UtcNow.AddSeconds(-2);
        await NotifyAsync(server, "transaction.completed", Transaction(TransactionId, subscriptionId, device.AccountId, paidAt));
        await NotifyAsync(server, "subscription.created", Subscription(subscriptionId, device.AccountId,
            periodEndsAt: paidAt.AddMonths(1), firstBilledAt: paidAt, transactionId: TransactionId));
        var (again, refusal) = await CheckoutAsync(server, device.Access.Token, new { plan = "SyncPro", period = "Yearly" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("change the plan", refusal.ToString(), StringComparison.Ordinal);
        Assert.Single(_paddle.Calls);
    }

    [FunctionalFact]
    public async Task GivenPaymentsOff_WhenACheckoutIsStarted_ThenTheEndpointIsNotFound()
    {
        // Arrange
        var server = Start(payments: false);
        var token = await IssueTokenAsync(server);

        // Act
        var (response, _) = await CheckoutAsync(server, token, new { plan = "Sync", period = "Monthly" });

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, _paddle.Requests);
    }

    [FunctionalFact]
    public async Task GivenNoAccessToken_WhenACheckoutIsStarted_ThenItIsUnauthorized()
    {
        // Arrange
        var server = Start();

        // Act
        var (response, _) = await CheckoutAsync(server, null, new { plan = "Sync", period = "Monthly" });

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, _paddle.Requests);
    }

    [FunctionalFact]
    public async Task GivenAPlanTheServerDoesNotSell_WhenACheckoutIsStarted_ThenItIsABadRequest()
    {
        // Arrange
        var server = Start();
        var token = await IssueTokenAsync(server);

        // Act
        var (response, _) = await CheckoutAsync(server, token, new { plan = "SyncUltra", period = "Monthly" });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _paddle.Requests);
    }

    [FunctionalFact]
    public async Task GivenPaddleFailing_WhenACheckoutIsStarted_ThenItIsUnavailable()
    {
        // Arrange
        _paddle.Status = HttpStatusCode.InternalServerError;
        _paddle.Body = """{"error":{"type":"api_error","code":"internal_error"}}""";
        var server = Start();
        var token = await IssueTokenAsync(server);

        // Act
        var (response, _) = await CheckoutAsync(server, token, new { plan = "Sync", period = "Yearly" });

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenTheAccountSpentItsBudget_WhenACheckoutIsStarted_ThenItIsRefusedWithRetryAfter()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_CHECKOUT_PERMIT_LIMIT", "1");
        var server = Start();
        var token = await IssueTokenAsync(server);
        Assert.Equal(HttpStatusCode.OK, (await CheckoutAsync(server, token, new { plan = "Sync", period = "Monthly" })).Response.StatusCode);

        // Act
        var (response, _) = await CheckoutAsync(server, token, new { plan = "Sync", period = "Monthly" });

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(TimeSpan.FromHours(1), response.Headers.RetryAfter?.Delta);
        Assert.Equal(1, _paddle.Requests);
    }

    [FunctionalFact]
    public void GivenAPaddleTestApiOutsideTheE2EEnvironment_WhenTheServerStarts_ThenItRefusesTo()
    {
        // Arrange
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        Env.Set("MOSAIC_PADDLE_TEST_API_URL", "http://127.0.0.1:9/");

        // Act
        var starting = () => StartServer(options => options.EnvironmentName = "Production");

        // Assert
        Assert.ThrowsAny<Exception>(starting);
    }
}
