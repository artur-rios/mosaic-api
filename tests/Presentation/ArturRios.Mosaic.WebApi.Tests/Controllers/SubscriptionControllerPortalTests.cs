using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Registration;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ArturRios.Mosaic.WebApi.Tests.Support.PaddleNotifications;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     <c>POST /api/subscription/portal</c> (UC-74) end to end: the server asks Paddle (a stub) for a customer portal
///     session with Paddle's own identifiers alone, answers its links without logging them, and refuses what has nothing in
///     Paddle to manage; a cancellation made in the portal arrives as Paddle's notification, and the subscription shows as
///     cancelled and live until the end of the period paid (AF-01).
/// </summary>
public class SubscriptionControllerPortalTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string Route = "/api/subscription/portal";
    private const string CustomerId = "ctm_01hv6y1jedq4p1n0yqn5ba3ky4";
    private const string PortalToken = "pga_eyJhbGciOiJFZERTQSIsImtpZCI6Imp3a18wMWhkazBuOHE";
    private const string Portal = "https://sandbox-customer-portal.paddle.com/cpl_01j7zbyqs3vah3aafp4jf62qaw";

    private readonly RecordingLoggerProvider _logs = new();
    private readonly StubHandler _paddle = new(HttpStatusCode.Created);

    private static string Overview => $"{Portal}?action=overview&token={PortalToken}";

    private static string CancelLink(string subscriptionId) =>
        $"{Portal}?action=cancel_subscription&subscription_id={subscriptionId}&token={PortalToken}";

    private static string PaymentMethodLink(string subscriptionId) =>
        $"{Portal}?action=update_subscription_payment_method&subscription_id={subscriptionId}&token={PortalToken}";

    private static string SessionOf(string subscriptionId, string overview) =>
        $$$"""
           {"data":{"id":"cpls_01h4ge9r64c22exjsx0fy8b48b","customer_id":"{{{CustomerId}}}",
           "urls":{"general":{"overview":"{{{overview}}}"},"subscriptions":[{"id":"{{{subscriptionId}}}",
           "cancel_subscription":"{{{CancelLink(subscriptionId)}}}",
           "update_subscription_payment_method":"{{{PaymentMethodLink(subscriptionId)}}}"}]},
           "created_at":"2026-12-15T12:00:00.000000Z"},"meta":{"request_id":"r"}}
           """;

    private WebApiHost<Program> Start(bool payments = true)
    {
        if (payments)
        {
            foreach (var (name, value) in FunctionalFixture.PaymentsOn())
            {
                Env.Set(name, value);
            }
        }

        return StartServer(options =>
        {
            options.LoggerProviders.Add(_logs);
            options.ConfigureServices = services =>
                services.AddHttpClient(InfrastructureServiceCollectionExtensions.PaddleClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => _paddle);
        });
    }

    private static async Task<(HttpResponseMessage Response, JsonElement Body)> SendAsync(WebApiHost<Program> server,
        string? token, HttpMethod method, string route)
    {
        using var request = new HttpRequestMessage(method, route);

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        var response = await server.Client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);

        return (response, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static Task<(HttpResponseMessage Response, JsonElement Body)> OpenPortalAsync(WebApiHost<Program> server,
        string? token) =>
        SendAsync(server, token, HttpMethod.Post, Route);

    private static async Task NotifyAsync(WebApiHost<Program> server, string eventType, object data,
        DateTimeOffset occurredAt)
    {
        var response = await PostAsync(server, Envelope(eventType, data, occurredAt), DateTimeOffset.UtcNow, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>A checkout paid seconds ago, its period ending a month from then: its subscription's identifier and end.</summary>
    private static async Task<(string SubscriptionId, DateTimeOffset PeriodEnd)> SubscribeAsync(
        WebApiHost<Program> server, Guid accountId)
    {
        var paidAt = DateTimeOffset.UtcNow.AddSeconds(-30);
        var periodEnd = paidAt.AddMonths(1);
        var subscriptionId = NewId("sub");
        var transactionId = NewId("txn");
        await NotifyAsync(server, "transaction.completed", Transaction(transactionId, subscriptionId, accountId, paidAt),
            paidAt.AddSeconds(1));
        await NotifyAsync(server, "subscription.created",
            Subscription(subscriptionId, accountId, periodEndsAt: periodEnd, firstBilledAt: paidAt,
                transactionId: transactionId), paidAt.AddSeconds(2));

        return (subscriptionId, periodEnd);
    }

    private static async Task<string> AgentTokenAsync(WebApiHost<Program> server, SignedInDevice device)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await database.Devices.SingleAsync(x => x.PublicId == device.DeviceId, Token);
        stored.Kind = DeviceKind.Agent;
        await database.SaveChangesAsync(Token);

        return scope.ServiceProvider.GetRequiredService<IAccessTokenIssuer>()
            .Issue(new DeviceSessionIdentity(device.AccountId, device.DeviceId, DeviceKind.Agent)).Token;
    }

    private void NoLinkWasLogged() =>
        Assert.All(_logs.Entries, entry =>
        {
            Assert.DoesNotContain(PortalToken, entry.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("cpl_", entry.ToString(), StringComparison.Ordinal);
        });

    private static string[] Errors(JsonElement body) =>
        [.. body.GetProperty("errors").EnumerateArray().Select(error => error.GetString()!)];

    [FunctionalFact]
    public async Task GivenAPaidSubscription_WhenThePortalIsOpenedAndTheUserCancelsThere_ThenPaddleGotOnlyItsIdsAndTheSubscriptionStaysUntilThePeriodsEnd()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId);
        _paddle.Body = SessionOf(subscriptionId, Overview);

        // Act
        var (response, body) = await OpenPortalAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var data = body.GetProperty("data");
        Assert.Equal(Overview, data.GetProperty("overview").GetString());
        Assert.Equal(CancelLink(subscriptionId), data.GetProperty("cancel").GetString());
        Assert.Equal(PaymentMethodLink(subscriptionId), data.GetProperty("updatePaymentMethod").GetString());
        Assert.Equal([$"POST /customers/{CustomerId}/portal-sessions"], _paddle.Calls);
        Assert.Equal($"Bearer {FunctionalFixture.PaddleApiKey}", _paddle.LastAuthorization);
        Assert.Equal($$$"""{"subscription_ids":["{{{subscriptionId}}}"]}""", _paddle.LastBody);
        NoLinkWasLogged();

        // The User cancels in the portal: Paddle schedules the cancellation for the period's end and says so (AF-01).
        await NotifyAsync(server, "subscription.updated",
            Subscription(subscriptionId, device.AccountId, periodEndsAt: periodEnd, scheduledAction: "cancel"),
            DateTimeOffset.UtcNow.AddSeconds(-1));
        var (_, read) = await SendAsync(server, device.Access.Token, HttpMethod.Get, "/api/subscription");
        var subscription = read.GetProperty("data").GetProperty("subscription");
        Assert.Equal("Cancelled", subscription.GetProperty("status").GetString());
        Assert.True(subscription.GetProperty("active").GetBoolean());
        Assert.Equal(periodEnd.ToUnixTimeSeconds(),
            subscription.GetProperty("currentPeriodEndsAt").GetDateTimeOffset().ToUnixTimeSeconds());

        // Cancelled within the period paid, its invoices are still in the portal.
        var (again, _) = await OpenPortalAsync(server, device.Access.Token);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenPaymentsOff_WhenThePortalIsOpened_ThenTheEndpointIsNotFound()
    {
        // Arrange
        var server = Start(payments: false);
        var token = await IssueTokenAsync(server);

        // Act
        var (response, _) = await OpenPortalAsync(server, token);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, _paddle.Requests);
    }

    [FunctionalFact]
    public async Task GivenNoAccessToken_WhenThePortalIsOpened_ThenItIsUnauthorized()
    {
        // Arrange
        var server = Start();

        // Act
        var (response, _) = await OpenPortalAsync(server, null);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, _paddle.Requests);
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItOpensThePortal_ThenItIsRefused()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await SubscribeAsync(server, device.AccountId);
        var agentToken = await AgentTokenAsync(server, device);

        // Act
        var (response, body) = await OpenPortalAsync(server, agentToken);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal([SubscriptionMessages.AgentDeviceCannotManageBilling], Errors(body));
        Assert.Equal(0, _paddle.Requests);
    }

    [FunctionalFact]
    public async Task GivenAnAccountWithoutAPaidSubscription_WhenThePortalIsOpened_ThenThereIsNothingToManage()
    {
        // Arrange
        var server = Start();
        var token = await IssueTokenAsync(server);

        // Act
        var (response, body) = await OpenPortalAsync(server, token);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal([SubscriptionMessages.NoPaidSubscriptionToManage], Errors(body));
        Assert.Equal(0, _paddle.Requests);
    }

    [FunctionalFact]
    public async Task GivenPaddleFailing_WhenThePortalIsOpened_ThenItIsUnavailable()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await SubscribeAsync(server, device.AccountId);
        _paddle.Status = HttpStatusCode.InternalServerError;
        _paddle.Body = """{"error":{"type":"api_error","code":"internal_error"}}""";

        // Act
        var (response, body) = await OpenPortalAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal([SubscriptionMessages.PortalUnavailable], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenPaddleAnswersAnOverviewOnAnUnexpectedHost_WhenThePortalIsOpened_ThenItIsUnavailableAndOnlyTheHostIsLogged()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var (subscriptionId, _) = await SubscribeAsync(server, device.AccountId);
        _paddle.Body = SessionOf(subscriptionId,
            $"https://portal.paddle.example/cpl_01j7zbyqs3vah3aafp4jf62qaw?action=overview&token={PortalToken}");

        // Act
        var (response, _) = await OpenPortalAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        // Serilog quotes the host as it renders the entry.
        Assert.Contains(_logs.Entries, entry =>
            entry.ToString().Contains("Paddle answered a customer portal link on an unexpected host", StringComparison.Ordinal)
            && entry.ToString().Contains("portal.paddle.example", StringComparison.Ordinal));
        NoLinkWasLogged();
    }

    [FunctionalFact]
    public async Task GivenTheAccountSpentItsBudget_WhenThePortalIsOpened_ThenItIsRefusedWithRetryAfter()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_PORTAL_PERMIT_LIMIT", "1");
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var (subscriptionId, _) = await SubscribeAsync(server, device.AccountId);
        _paddle.Body = SessionOf(subscriptionId, Overview);
        Assert.Equal(HttpStatusCode.OK, (await OpenPortalAsync(server, device.Access.Token)).Response.StatusCode);

        // Act
        var (response, _) = await OpenPortalAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(TimeSpan.FromHours(1), response.Headers.RetryAfter?.Delta);
        Assert.Equal(1, _paddle.Requests);
    }
}
