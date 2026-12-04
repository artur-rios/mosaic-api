using System.Net;
using System.Text;
using ArturRios.Mosaic.Infrastructure.Paddle;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     Paddle's side is played by the tests: notifications signed with the test secret, as Paddle signs them, or
///     with a bad signature, a stale timestamp, or sent twice.
/// </summary>
public class PaddleNotificationControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string Route = "/api/paddle/notifications";
    private const string Marker = "body-marker-that-must-never-be-logged";

    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly RecordingLoggerProvider _logs = new();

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

    private static string Body(string notificationId) =>
        $$$"""
           {"event_id":"evt_{{{Guid.NewGuid():N}}}","event_type":"subscription.created","occurred_at":"2026-12-03T11:59:58.000000Z","notification_id":"{{{notificationId}}}","data":{"custom_data":"{{{Marker}}}"}}
           """;

    private static string NewNotificationId() => $"ntf_{Guid.NewGuid():N}";

    private string Sign(string body, DateTimeOffset? at = null, string secret = FunctionalFixture.NotificationSecret)
    {
        var timestamp = (at ?? _clock.GetUtcNow()).ToUnixTimeSeconds().ToString();
        var signature = PaddleSignatureVerifier.Sign(secret, timestamp, Encoding.UTF8.GetBytes(body));

        return $"ts={timestamp};h1={Convert.ToHexStringLower(signature)}";
    }

    private static Task<HttpResponseMessage> PostAsync(WebApiHost<Program> server, string body, string? signature)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Route)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        if (signature is not null)
        {
            request.Headers.Add("Paddle-Signature", signature);
        }

        return server.Client.SendAsync(request, Token);
    }

    private static Task<int> CountAsync(WebApiHost<Program> server, string notificationId) =>
        QueryDatabaseAsync(server, database =>
            database.PaddleNotifications.CountAsync(notification => notification.NotificationId == notificationId, Token));

    [FunctionalFact]
    public async Task GivenPaymentsOff_WhenANotificationArrives_ThenTheEndpointDoesNotExist()
    {
        // Arrange
        var server = StartServer();
        var body = Body(NewNotificationId());

        // Act
        var response = await PostAsync(server, body, Sign(body));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenASignedFreshNotification_WhenItArrives_ThenItIsRecordedOnceAndPaddleIsAnswered200()
    {
        // Arrange
        var server = StartWithPayments();
        var id = NewNotificationId();
        var body = Body(id);

        // Act
        var response = await PostAsync(server, body, Sign(body));

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await CountAsync(server, id));
        var recorded = await QueryDatabaseAsync(server, database =>
            database.PaddleNotifications.SingleAsync(notification => notification.NotificationId == id, Token));
        Assert.Equal("subscription.created", recorded.EventType);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 11, 59, 58, TimeSpan.Zero), recorded.OccurredAt);
        Assert.Equal(_clock.GetUtcNow().ToUnixTimeMilliseconds(), recorded.ProcessedAt.ToUnixTimeMilliseconds());
    }

    [FunctionalFact]
    public async Task GivenANotificationPaddleRepeats_WhenItArrivesAgain_ThenItIsAnswered200AndNotRecordedTwice()
    {
        // Arrange
        var server = StartWithPayments();
        var id = NewNotificationId();
        var body = Body(id);
        await PostAsync(server, body, Sign(body));

        // Act
        var repeated = await PostAsync(server, body, Sign(body));

        // Assert
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Contains("already recorded", await repeated.Content.ReadAsStringAsync(Token));
        Assert.Equal(1, await CountAsync(server, id));
    }

    [FunctionalFact]
    public async Task GivenABadSignature_WhenANotificationArrives_ThenItIsRefused401AndNothingIsRecorded()
    {
        // Arrange
        var server = StartWithPayments();
        var id = NewNotificationId();
        var body = Body(id);

        // Act
        var response = await PostAsync(server, body, Sign(body, secret: "pdl_ntfset_not_the_real_secret"));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await CountAsync(server, id));
    }

    [FunctionalFact]
    public async Task GivenAStaleTimestamp_WhenANotificationArrives_ThenItIsRefused401AsAReplay()
    {
        // Arrange
        var server = StartWithPayments();
        var id = NewNotificationId();
        var body = Body(id);
        var signature = Sign(body, at: _clock.GetUtcNow().AddSeconds(-60));

        // Act
        var response = await PostAsync(server, body, signature);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await CountAsync(server, id));
    }

    [FunctionalFact]
    public async Task GivenNoSignature_WhenANotificationArrives_ThenItIsRefused401()
    {
        // Arrange
        var server = StartWithPayments();

        // Act
        var response = await PostAsync(server, Body(NewNotificationId()), null);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenASignedBodyThatIsNotANotification_WhenItArrives_ThenItIsRefused400()
    {
        // Arrange
        var server = StartWithPayments();
        const string body = """{"hello":"paddle"}""";

        // Act
        var response = await PostAsync(server, body, Sign(body));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenABodyOverTheLimit_WhenItArrives_ThenItIsRefused413()
    {
        // Arrange
        var server = StartWithPayments();
        var body = new string('x', 1024 * 1024 + 1);

        // Act
        var response = await PostAsync(server, body, Sign(body));

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenMoreNotificationsThanTheLimitFromOneAddress_WhenTheyArrive_ThenTheRestAreRefused429WithRetryAfter()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_PADDLE_PERMIT_LIMIT", "2");
        Env.Set("MOSAIC_RATE_LIMIT_PADDLE_WINDOW_SECONDS", "60");
        var server = StartWithPayments();

        // Act
        var responses = new List<HttpResponseMessage>();

        for (var index = 0; index < 3; index++)
        {
            var body = Body(NewNotificationId());
            responses.Add(await PostAsync(server, body, Sign(body)));
        }

        // Assert
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests],
            responses.Select(response => response.StatusCode));
        Assert.True(int.Parse(responses[2].Headers.GetValues("Retry-After").Single()) is > 0 and <= 60);
    }

    [FunctionalFact]
    public async Task GivenNotificationsAcceptedAndRefused_WhenTheyAreLogged_ThenNoBodyOrSignatureIsInTheLog()
    {
        // Arrange
        var server = StartWithPayments();
        var good = Body(NewNotificationId());
        var bad = Body(NewNotificationId());
        var goodSignature = Sign(good);
        var badSignature = Sign(bad, secret: "pdl_ntfset_not_the_real_secret");

        // Act
        await PostAsync(server, good, goodSignature);
        await PostAsync(server, bad, badSignature);

        // Assert
        Assert.Contains(_logs.Entries, entry => entry.Message.StartsWith("Recorded a Paddle"));
        Assert.Contains(_logs.Entries, entry => entry.Message.Contains("Refused a Paddle notification"));
        Assert.All(_logs.Entries, entry =>
        {
            Assert.DoesNotContain(Marker, entry.ToString());
            Assert.DoesNotContain(goodSignature[(goodSignature.IndexOf("h1=") + 3)..], entry.ToString());
            Assert.DoesNotContain(badSignature[(badSignature.IndexOf("h1=") + 3)..], entry.ToString());
        });
    }
}
