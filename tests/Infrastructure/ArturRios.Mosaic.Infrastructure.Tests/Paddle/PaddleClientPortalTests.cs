using System.Net;
using ArturRios.Mosaic.Infrastructure.Paddle;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Logging;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Tests.Paddle;

/// <summary>
///     <see cref="PaddleClient.CreatePortalSessionAsync" /> (UC-74 step 1): Paddle's customer portal session for the
///     account's customer and subscription, its links taken only on Paddle's portal hosts and never logged.
/// </summary>
public class PaddleClientPortalTests
{
    private const string CustomerId = "ctm_01hv6y1jedq4p1n0yqn5ba3ky4";
    private const string SubscriptionId = "sub_01hv8x29kz0t586xy6zn1a62ny";
    private const string Token = "pga_eyJhbGciOiJFZERTQSIsImtpZCI6Imp3a18wMWhkazBuOHE";
    private const string Portal = "https://sandbox-customer-portal.paddle.com/cpl_01j7zbyqs3vah3aafp4jf62qaw";

    private static readonly string s_overview = $"{Portal}?action=overview&token={Token}";

    private static readonly string s_cancel =
        $"{Portal}?action=cancel_subscription&subscription_id={SubscriptionId}&token={Token}";

    private static readonly string s_paymentMethod =
        $"{Portal}?action=update_subscription_payment_method&subscription_id={SubscriptionId}&token={Token}";

    private readonly RecordingLoggerProvider _logs = new();

    private PaddleClient Client(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://sandbox-api.paddle.com/") },
            new LoggerFactory([_logs]).CreateLogger<PaddleClient>());

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    private static string Answer(string overview, string subscriptions) =>
        $$$"""
           {"data":{"id":"cpls_01h4ge9r64c22exjsx0fy8b48b","customer_id":"{{{CustomerId}}}",
           "urls":{"general":{"overview":"{{{overview}}}"},"subscriptions":{{{subscriptions}}}},
           "created_at":"2026-12-15T12:00:00.000000Z"},"meta":{"request_id":"r"}}
           """;

    private static string SubscriptionLinks(string id, string cancel, string paymentMethod) =>
        $$$"""
           [{"id":"{{{id}}}","cancel_subscription":"{{{cancel}}}",
           "update_subscription_payment_method":"{{{paymentMethod}}}","view_subscription":"{{{Portal}}}?action=view"}]
           """;

    private void NoLinkWasLogged() =>
        Assert.All(_logs.Entries, entry =>
        {
            Assert.DoesNotContain(Token, entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("cpl_", entry.Message, StringComparison.Ordinal);
        });

    [UnitFact]
    public async Task GivenPaddlesSession_WhenAPortalSessionIsCreated_ThenItSendsOnlyTheSubscriptionAndAnswersItsLinks()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Created,
            Answer(s_overview, SubscriptionLinks(SubscriptionId, s_cancel, s_paymentMethod)));

        // Act
        var session = await Client(handler).CreatePortalSessionAsync(CustomerId, SubscriptionId, CancellationToken);

        // Assert
        Assert.NotNull(session);
        Assert.Equal(new Uri(s_overview), session.Overview);
        Assert.Equal(new Uri(s_cancel), session.Cancel);
        Assert.Equal(new Uri(s_paymentMethod), session.UpdatePaymentMethod);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri($"https://sandbox-api.paddle.com/customers/{CustomerId}/portal-sessions"), request.RequestUri);
        Assert.Equal($$$"""{"subscription_ids":["{{{SubscriptionId}}}"]}""", Assert.Single(handler.RequestBodies));
        NoLinkWasLogged();
    }

    [UnitFact]
    public async Task GivenPaddleAnswersTheLiveHost_WhenAPortalSessionIsCreated_ThenItsLinksAreTaken()
    {
        // Arrange
        var live = s_overview.Replace("sandbox-customer-portal", "customer-portal", StringComparison.Ordinal);
        var handler = new StubHandler(HttpStatusCode.Created, Answer(live, "[]"));

        // Act
        var session = await Client(handler).CreatePortalSessionAsync(CustomerId, SubscriptionId, CancellationToken);

        // Assert
        Assert.Equal(new Uri(live), session?.Overview);
        Assert.Null(session?.Cancel);
        Assert.Null(session?.UpdatePaymentMethod);
    }

    [UnitFact]
    public async Task GivenNoLinksForTheSubscription_WhenAPortalSessionIsCreated_ThenOnlyTheOverviewIsAnswered()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Created,
            Answer(s_overview, SubscriptionLinks("sub_01hv8x29kz0t586xy6zn1a6zzz", s_cancel, s_paymentMethod)));

        // Act
        var session = await Client(handler).CreatePortalSessionAsync(CustomerId, SubscriptionId, CancellationToken);

        // Assert
        Assert.Equal(new Uri(s_overview), session?.Overview);
        Assert.Null(session?.Cancel);
        Assert.Null(session?.UpdatePaymentMethod);
    }

    [UnitTheory]
    [InlineData("http://sandbox-customer-portal.paddle.com/cpl_1?action=cancel_subscription")]
    [InlineData("https://user:secret@sandbox-customer-portal.paddle.com/cpl_1?action=cancel_subscription")]
    [InlineData("https://sandbox-customer-portal.paddle.com.evil.example/cpl_1")]
    [InlineData("https://evil.example/cpl_1")]
    [InlineData("not a link")]
    public async Task GivenAnUnusableSubscriptionLink_WhenAPortalSessionIsCreated_ThenThatLinkIsLeftOut(string link)
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Created,
            Answer(s_overview, SubscriptionLinks(SubscriptionId, link, s_paymentMethod)));

        // Act
        var session = await Client(handler).CreatePortalSessionAsync(CustomerId, SubscriptionId, CancellationToken);

        // Assert
        Assert.Equal(new Uri(s_overview), session?.Overview);
        Assert.Null(session?.Cancel);
        Assert.Equal(new Uri(s_paymentMethod), session?.UpdatePaymentMethod);
    }

    [UnitFact]
    public async Task GivenAnOverviewOnAnUnexpectedHost_WhenAPortalSessionIsCreated_ThenThereIsNoneAndOnlyTheHostIsLogged()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Created,
            Answer($"https://portal.paddle.example/cpl_01j7zbyqs3vah3aafp4jf62qaw?action=overview&token={Token}", "[]"));

        // Act
        var session = await Client(handler).CreatePortalSessionAsync(CustomerId, SubscriptionId, CancellationToken);

        // Assert
        Assert.Null(session);
        var entry = Assert.Single(_logs.Entries);
        Assert.Equal("Paddle answered a customer portal link on an unexpected host portal.paddle.example", entry.Message);
        NoLinkWasLogged();
    }

    [UnitTheory]
    [InlineData("http://sandbox-customer-portal.paddle.com/cpl_1?action=overview")]
    [InlineData("https://user:secret@sandbox-customer-portal.paddle.com/cpl_1")]
    [InlineData("https://sandbox-customer-portal.paddle.com:8443/cpl_1")]
    [InlineData("/cpl_1?action=overview")]
    public async Task GivenAnUnusableOverview_WhenAPortalSessionIsCreated_ThenThereIsNone(string overview)
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Created, Answer(overview, "[]"));

        // Act
        var session = await Client(handler).CreatePortalSessionAsync(CustomerId, SubscriptionId, CancellationToken);

        // Assert
        Assert.Null(session);
        NoLinkWasLogged();
    }

    [UnitFact]
    public async Task GivenAnOverviewTooLong_WhenAPortalSessionIsCreated_ThenThereIsNone()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Created, Answer(s_overview + new string('a', 4096), "[]"));

        // Act
        var session = await Client(handler).CreatePortalSessionAsync(CustomerId, SubscriptionId, CancellationToken);

        // Assert
        Assert.Null(session);
    }

    [UnitTheory]
    [InlineData(HttpStatusCode.NotFound, """{"error":{"type":"request_error","code":"entity_not_found"}}""")]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"type":"request_error","code":"forbidden"}}""")]
    [InlineData(HttpStatusCode.InternalServerError, """{"error":{"type":"api_error","code":"internal_error"}}""")]
    [InlineData(HttpStatusCode.Created, "not json")]
    [InlineData(HttpStatusCode.Created, """{"data":{"urls":{"general":{}}}}""")]
    [InlineData(HttpStatusCode.Created, """{"data":[]}""")]
    public async Task GivenPaddleRefusesOrAnswersNoSession_WhenAPortalSessionIsCreated_ThenThereIsNone(
        HttpStatusCode status, string body)
    {
        // Arrange
        var handler = new StubHandler(status, body);

        // Act
        var session = await Client(handler).CreatePortalSessionAsync(CustomerId, SubscriptionId, CancellationToken);

        // Assert
        Assert.Null(session);
    }

    [UnitFact]
    public async Task GivenPaddleUnreachable_WhenAPortalSessionIsCreated_ThenThereIsNone()
    {
        // Arrange
        var handler = StubHandler.Throwing(new HttpRequestException("Name or service not known"));

        // Act
        var session = await Client(handler).CreatePortalSessionAsync(CustomerId, SubscriptionId, CancellationToken);

        // Assert
        Assert.Null(session);
    }

    [UnitTheory]
    [InlineData("ctm_X/../transactions", SubscriptionId)]
    [InlineData(CustomerId, "sub_1\"],\"x\":[\"")]
    [InlineData("", SubscriptionId)]
    public async Task GivenAnIdentifierNotOfPaddle_WhenAPortalSessionIsCreated_ThenPaddleIsNotAsked(string customerId,
        string subscriptionId)
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Created, Answer(s_overview, "[]"));

        // Act
        var session = await Client(handler).CreatePortalSessionAsync(customerId, subscriptionId, CancellationToken);

        // Assert
        Assert.Null(session);
        Assert.Empty(handler.Requests);
    }

    [UnitFact]
    public async Task GivenNoPayments_WhenAPortalSessionIsCreated_ThenThereIsNone()
    {
        // Act
        var session = await new NoPaddleClient().CreatePortalSessionAsync(CustomerId, SubscriptionId, CancellationToken);

        // Assert
        Assert.Null(session);
    }
}
