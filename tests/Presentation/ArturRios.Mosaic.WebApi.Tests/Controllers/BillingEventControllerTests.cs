using System.Net;
using System.Text;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using ArturRios.Mosaic.Shared.Messages;
using static ArturRios.Mosaic.WebApi.Tests.Support.MonetaEvents;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     Moneta's side is played by the tests: events signed with the test secret as Standard Webhooks signs them, or with
///     a bad signature, a stale timestamp, or sent twice.
/// </summary>
public class BillingEventControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string WrongSecret = "whsec_bm90LXRoZS1mdW5jdGlvbmFsLXRlc3RzLXNlY3JldA==";

    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly RecordingLoggerProvider _logs = new();

    private DateTimeOffset Now => _clock.GetUtcNow();

    private WebApiHost<Program> StartWithPayments()
    {
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        return StartServer(options =>
        {
            options.TimeProvider = _clock;
            options.LoggerProviders.Add(_logs);
        });
    }

    /// <summary>A subscription's creation for <paramref name="accountId" />, as Moneta would deliver it.</summary>
    private string Created(Guid? accountId, string? eventId = null) =>
        Envelope("subscription.created", Subscription(NewId("sub"), accountId, periodEndsAt: Now.AddMonths(1)),
            Now.AddSeconds(-2), eventId);

    private static Task<HttpResponseMessage> SendAsync(WebApiHost<Program> server, HttpRequestMessage request) =>
        server.Client.SendAsync(request, Token);

    private static Task<int> CountAsync(WebApiHost<Program> server, string eventId) =>
        QueryDatabaseAsync(server, database => database.BillingEvents.CountAsync(x => x.EventId == eventId, Token));

    [FunctionalFact]
    public async Task GivenPaymentsOff_WhenAnEventArrives_ThenTheEndpointDoesNotExist()
    {
        // Arrange
        var server = StartServer();

        // Act
        var response = await SendAsync(server, Request(Created(Guid.NewGuid()), DateTimeOffset.UtcNow));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenASignedFreshEventOfAnAccountsSubscription_WhenItArrives_ThenItIsRecordedOnceAndAnswered200()
    {
        // Arrange
        var server = StartWithPayments();
        var device = await SignInDeviceAsync(server);
        var eventId = NewId("evt");

        // Act
        var response = await SendAsync(server, Request(Created(device.AccountId, eventId), Now));

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var recorded = await QueryDatabaseAsync(server, database =>
            database.BillingEvents.SingleAsync(x => x.EventId == eventId, Token));
        Assert.Equal("subscription.created", recorded.EventType);
        Assert.Equal(Now.AddSeconds(-2).ToUnixTimeMilliseconds(), recorded.OccurredAt.ToUnixTimeMilliseconds());
        Assert.Equal(Now.ToUnixTimeMilliseconds(), recorded.ProcessedAt.ToUnixTimeMilliseconds());
    }

    [FunctionalFact]
    public async Task GivenAnEventMonetaRepeats_WhenItArrivesAgain_ThenItIsAnswered200AndNotRecordedTwice()
    {
        // Arrange
        var server = StartWithPayments();
        var device = await SignInDeviceAsync(server);
        var eventId = NewId("evt");
        var body = Created(device.AccountId, eventId);
        await SendAsync(server, Request(body, Now));

        // Act
        var repeated = await SendAsync(server, Request(body, Now));

        // Assert
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Contains("already recorded", await repeated.Content.ReadAsStringAsync(Token));
        Assert.Equal(1, await CountAsync(server, eventId));
    }

    [FunctionalFact]
    public async Task GivenAnEventOfASubscriptionNoAccountHolds_WhenItArrives_ThenItIsAnswered200AndNotRecorded()
    {
        // Arrange
        var server = StartWithPayments();
        var eventId = NewId("evt");

        // Act
        var response = await SendAsync(server, Request(Created(null, eventId), Now));

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(BillingEventMessages.Ignored, await response.Content.ReadAsStringAsync(Token));
        Assert.Equal(0, await CountAsync(server, eventId));
    }

    [FunctionalFact]
    public async Task GivenABadSignature_WhenAnEventArrives_ThenItIsRefused401AndNothingIsRecorded()
    {
        // Arrange
        var server = StartWithPayments();
        var device = await SignInDeviceAsync(server);
        var eventId = NewId("evt");

        // Act
        var response = await SendAsync(server, Request(Created(device.AccountId, eventId), Now, WrongSecret));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await CountAsync(server, eventId));
    }

    [FunctionalFact]
    public async Task GivenAStaleTimestamp_WhenAnEventArrives_ThenItIsRefused401AsAReplay()
    {
        // Arrange
        var server = StartWithPayments();
        var device = await SignInDeviceAsync(server);
        var eventId = NewId("evt");

        // Act
        var response = await SendAsync(server, Request(Created(device.AccountId, eventId), Now.AddMinutes(-30)));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await CountAsync(server, eventId));
    }

    [FunctionalFact]
    public async Task GivenNoSignature_WhenAnEventArrives_ThenItIsRefused401()
    {
        // Arrange
        var server = StartWithPayments();

        // Act
        var response = await SendAsync(server, Request(Created(Guid.NewGuid()), Now, signed: false));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenASignedBodyThatIsNotAnEvent_WhenItArrives_ThenItIsRefused400()
    {
        // Arrange
        var server = StartWithPayments();

        // Act
        var response = await SendAsync(server, Request("""{"hello":"moneta"}""", Now));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenABodyOverTheLimit_WhenItArrives_ThenItIsRefused413()
    {
        // Arrange
        var server = StartWithPayments();

        // Act
        var response = await SendAsync(server, Request(new string('x', 1024 * 1024 + 1), Now));

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenMoreEventsThanTheLimitFromOneAddress_WhenTheyArrive_ThenTheRestAreRefused429WithRetryAfter()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_BILLING_EVENTS_PERMIT_LIMIT", "2");
        Env.Set("MOSAIC_RATE_LIMIT_BILLING_EVENTS_WINDOW_SECONDS", "60");
        var server = StartWithPayments();

        // Act
        var responses = new List<HttpResponseMessage>();

        for (var index = 0; index < 3; index++)
        {
            responses.Add(await SendAsync(server, Request(Created(null), Now)));
        }

        // Assert
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests],
            responses.Select(response => response.StatusCode));
        Assert.True(int.Parse(responses[2].Headers.GetValues("Retry-After").Single()) is > 0 and <= 60);
    }

    [FunctionalFact]
    public async Task GivenEventsAcceptedAndRefused_WhenTheyAreLogged_ThenNoBodySignatureOrIdIsInTheLog()
    {
        // Arrange
        var server = StartWithPayments();
        var device = await SignInDeviceAsync(server);
        var subscriptionId = NewId("sub");
        var good = Envelope("subscription.created", Subscription(subscriptionId, device.AccountId,
            periodEndsAt: Now.AddMonths(1)), Now.AddSeconds(-2));
        var goodRequest = Request(good, Now);
        var badRequest = Request(Created(device.AccountId), Now, WrongSecret);
        var signatures = new[] { goodRequest, badRequest }
            .Select(request => request.Headers.GetValues("webhook-signature").Single()[3..]).ToList();

        // Act
        await SendAsync(server, goodRequest);
        await SendAsync(server, badRequest);

        // Assert
        // Serilog quotes the event type as it renders the entry.
        Assert.Contains(_logs.Entries, entry => entry.Message.StartsWith("Recorded a \"subscription.created\" billing event"));
        Assert.Contains(_logs.Entries, entry => entry.Message.StartsWith("Refused a billing event"));
        Assert.All(_logs.Entries, entry =>
        {
            Assert.DoesNotContain(subscriptionId, entry.ToString());
            Assert.DoesNotContain(CustomerId, entry.ToString());
            Assert.DoesNotContain(device.AccountId.ToString(), entry.ToString());
            Assert.All(signatures, signature => Assert.DoesNotContain(signature, entry.ToString()));
        });
    }
}
