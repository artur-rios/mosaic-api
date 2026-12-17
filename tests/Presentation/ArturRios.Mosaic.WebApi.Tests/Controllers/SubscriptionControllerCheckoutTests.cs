using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Billing;
using ArturRios.Billing.Moneta.Registration;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using Microsoft.Extensions.DependencyInjection;
using ArturRios.Mosaic.Shared.Messages;
using static ArturRios.Mosaic.WebApi.Tests.Support.MonetaEvents;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     <c>POST /api/subscription/checkout</c> (UC-72 step 2) end to end: the server asks Moneta (a fake) for a hosted checkout
///     of the plan's price with the account's public identifier alone as its reference, answers the checkout's address,
///     and, once Moneta's signed event of the subscription arrives (step 4), refuses another checkout while the
///     subscription is live (AF-04).
/// </summary>
public class SubscriptionControllerCheckoutTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string Route = "/api/subscription/checkout";
    private readonly FakeMoneta _moneta = new();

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
            services.AddHttpClient(MonetaBillingRegistration.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => _moneta));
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

    private static async Task NotifyAsync(WebApiHost<Program> server, string type, object data)
    {
        var now = DateTimeOffset.UtcNow;
        var response = await PostAsync(server, Envelope(type, data, now.AddSeconds(-1)), now, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenAnAccountWithoutAPlan_WhenItChecksOutAndPays_ThenMonetaGotOnlyItsPublicIdAndAnotherCheckoutIsRefused()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var (response, body) = await CheckoutAsync(server, device.Access.Token, new { plan = "SyncPlus", period = "Monthly" });

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = body.GetProperty("data");
        Assert.Equal(FakeMoneta.CheckoutId, data.GetProperty("checkoutId").GetString());
        Assert.Equal(FakeMoneta.CheckoutUrl, data.GetProperty("checkoutUrl").GetString());
        Assert.False(data.TryGetProperty("transactionId", out _));
        Assert.Equal([FakeMoneta.Checkouts], _moneta.Calls);
        Assert.Equal($"Bearer {FunctionalFixture.MonetaApiKey}", _moneta.LastAuthorization);
        var sent = JsonDocument.Parse(Assert.Single(_moneta.Sent).Body!).RootElement;
        Assert.Equal(SyncPlusMonthly, sent.GetProperty("priceId").GetString());
        Assert.Equal(1, sent.GetProperty("quantity").GetInt32());
        Assert.Equal(device.AccountId.ToString("D"), sent.GetProperty("reference").GetString());
        Assert.Equal("https://mosaic.test/checkout/done", sent.GetProperty("successUrl").GetString());
        Assert.False(sent.TryGetProperty("email", out _));
        Assert.False(sent.TryGetProperty("customerId", out _));
        Assert.Equal(ReferenceProof.Fields(device.AccountId.ToString("D"), FunctionalFixture.WebhookSecret, null),
            sent.GetProperty("metadata").Deserialize<Dictionary<string, string>>());

        // Moneta's event of the subscription carries the metadata the checkout had (step 4).
        var paidAt = DateTimeOffset.UtcNow.AddSeconds(-2);
        await NotifyAsync(server, "subscription.created", Subscription(NewId("sub"), device.AccountId,
            periodEndsAt: paidAt.AddMonths(1)));
        var (again, refusal) = await CheckoutAsync(server, device.Access.Token, new { plan = "SyncPro", period = "Yearly" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("change the plan", refusal.ToString(), StringComparison.Ordinal);
        Assert.Single(_moneta.Calls);
    }

    [FunctionalFact]
    public async Task GivenASubscriptionSuspendedForAPaymentOverdue_WhenACheckoutIsStarted_ThenItIsRefusedToBePaidInstead()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await NotifyAsync(server, "subscription.created", Subscription(NewId("sub"), device.AccountId, "Suspended",
            periodEndsAt: DateTimeOffset.UtcNow.AddDays(-3)));

        // Act
        var (response, body) = await CheckoutAsync(server, device.Access.Token, new { plan = "Sync", period = "Monthly" });

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(SubscriptionMessages.SubscriptionUnpaid, body.GetProperty("errors")[0].GetString());
        Assert.Empty(_moneta.Calls);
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
        Assert.Empty(_moneta.Calls);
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
        Assert.Empty(_moneta.Calls);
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
        Assert.Empty(_moneta.Calls);
    }

    [FunctionalFact]
    public async Task GivenMonetaFailing_WhenACheckoutIsStarted_ThenItIsUnavailable()
    {
        // Arrange
        _moneta.Unavailable(FakeMoneta.Checkouts);
        var server = Start();
        var token = await IssueTokenAsync(server);

        // Act
        var (response, body) = await CheckoutAsync(server, token, new { plan = "Sync", period = "Yearly" });

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(SubscriptionMessages.BillingUnavailable, body.GetProperty("errors")[0].GetString());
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
        Assert.Single(_moneta.Calls);
    }

    [FunctionalFact]
    public async Task GivenAMonetaTestApiOutsideTheE2EEnvironment_WhenACheckoutIsStarted_ThenItIsIgnoredAndMonetaIsAsked()
    {
        // Arrange
        Env.Set("MOSAIC_MONETA_TEST_API_URL", "http://127.0.0.1:9/");
        var server = Start();
        var token = await IssueTokenAsync(server);

        // Act
        var (response, _) = await CheckoutAsync(server, token, new { plan = "Sync", period = "Monthly" });

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([FakeMoneta.Checkouts], _moneta.Calls);
        Assert.Equal(new Uri(FakeMoneta.BaseUrl).Authority, _moneta.LastAddress!.Authority);
    }

    [FunctionalFact]
    public void GivenTheE2ESettingsOnAHostOfAnotherEnvironment_WhenTheServerStarts_ThenItRefusesTo()
    {
        // Arrange
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        Env.Set("ASPNETCORE_ENVIRONMENT", "E2E");
        Env.Set("MOSAIC_MONETA_TEST_API_URL", "http://127.0.0.1:9/");

        // Act
        // The host runs as Production while the variable the settings read says E2E.
        var starting = () => StartServer(options =>
        {
            options.EnvironmentName = "Production";
            options.SetEnvironmentVariable = false;
        });

        // Assert
        Assert.ThrowsAny<Exception>(starting);
    }
}
