using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ArturRios.Billing.Moneta.Registration;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ArturRios.Mosaic.WebApi.Tests.Support.MonetaEvents;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     <c>POST /api/subscription/portal</c> (UC-74) end to end: the server asks Moneta (a fake) for a session link to its
///     customer area with Moneta's customer identifier alone, answers the link without logging it, and refuses what has
///     nothing in Moneta to manage; a cancellation made there arrives as Moneta's event, and the subscription shows as
///     cancelled and live until Moneta ends it (AF-01).
/// </summary>
public class SubscriptionControllerPortalTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string Route = "/api/subscription/portal";

    private readonly RecordingLoggerProvider _logs = new();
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

        return StartServer(options =>
        {
            options.LoggerProviders.Add(_logs);
            options.ConfigureServices = services =>
                services.AddHttpClient(MonetaBillingRegistration.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => _moneta);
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

    private static async Task NotifyAsync(WebApiHost<Program> server, object data, DateTimeOffset occurredAt)
    {
        var response = await PostAsync(server, Envelope("subscription.updated", data, occurredAt),
            DateTimeOffset.UtcNow, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>A checkout paid seconds ago, its period ending a month from then: its subscription's identifier and end.</summary>
    private static async Task<(string SubscriptionId, DateTimeOffset PeriodEnd)> SubscribeAsync(
        WebApiHost<Program> server, Guid accountId)
    {
        var paidAt = DateTimeOffset.UtcNow.AddSeconds(-30);
        var periodEnd = paidAt.AddMonths(1);
        var subscriptionId = NewId("sub");
        await NotifyAsync(server, Subscription(subscriptionId, accountId, periodEndsAt: periodEnd), paidAt.AddSeconds(2));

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
            Assert.DoesNotContain("sl_functional_tests_secret", entry.ToString(), StringComparison.Ordinal);
        });

    private static string[] Errors(JsonElement body) =>
        [.. body.GetProperty("errors").EnumerateArray().Select(error => error.GetString()!)];

    [FunctionalFact]
    public async Task GivenAPaidSubscription_WhenThePortalIsOpenedAndTheUserCancelsThere_ThenMonetaGotOnlyItsCustomerAndTheSubscriptionStaysUntilItEnds()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId);

        // Act
        var (response, body) = await OpenPortalAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var data = body.GetProperty("data");
        Assert.Equal(FakeMoneta.SessionUrl, data.GetProperty("url").GetString());
        Assert.False(data.TryGetProperty("overview", out _));
        Assert.Equal([$"POST /customers/{CustomerId}/session-links"], _moneta.Calls);
        Assert.Equal($"Bearer {FunctionalFixture.MonetaApiKey}", _moneta.LastAuthorization);
        Assert.DoesNotContain(subscriptionId, Assert.Single(_moneta.Sent).Body ?? string.Empty, StringComparison.Ordinal);
        NoLinkWasLogged();

        // The User cancels in the customer area: Moneta cancels at the period's end and says so (AF-01).
        await NotifyAsync(server, Subscription(subscriptionId, device.AccountId, periodEndsAt: periodEnd,
            cancelAtPeriodEnd: true), DateTimeOffset.UtcNow.AddSeconds(-1));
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
    public async Task GivenASubscriptionSuspendedForAPaymentOverdue_WhenThePortalIsOpened_ThenItOpensToPayIt()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var (subscriptionId, _) = await SubscribeAsync(server, device.AccountId);
        await NotifyAsync(server, Subscription(subscriptionId, device.AccountId, "Suspended",
            periodEndsAt: DateTimeOffset.UtcNow.AddDays(-3)), DateTimeOffset.UtcNow.AddSeconds(-1));

        // Act
        var (response, body) = await OpenPortalAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(FakeMoneta.SessionUrl, body.GetProperty("data").GetProperty("url").GetString());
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
        Assert.Empty(_moneta.Calls);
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
        Assert.Empty(_moneta.Calls);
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
        Assert.Empty(_moneta.Calls);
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
        Assert.Empty(_moneta.Calls);
    }

    [FunctionalFact]
    public async Task GivenMonetaFailing_WhenThePortalIsOpened_ThenItIsUnavailable()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await SubscribeAsync(server, device.AccountId);
        _moneta.Unavailable(FakeMoneta.SessionLinks);

        // Act
        var (response, body) = await OpenPortalAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal([SubscriptionMessages.BillingUnavailable], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenTheAccountSpentItsBudget_WhenThePortalIsOpened_ThenItIsRefusedWithRetryAfter()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_PORTAL_PERMIT_LIMIT", "1");
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await SubscribeAsync(server, device.AccountId);
        Assert.Equal(HttpStatusCode.OK, (await OpenPortalAsync(server, device.Access.Token)).Response.StatusCode);

        // Act
        var (response, _) = await OpenPortalAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(TimeSpan.FromHours(1), response.Headers.RetryAfter?.Delta);
        Assert.Single(_moneta.Calls);
    }
}
