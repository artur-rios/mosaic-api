using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Calendar;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-43, end to end on the server: the web version's pass-through, <c>POST /api/calendar-feed</c> (FR-CA-11), against
///     a calendar provider on a real local port. The server runs in the E2E environment with that provider's 127.0.0.1 as
///     its one test host, the only way it reaches a loopback address; the same provider by <c>localhost</c> stands for a
///     private address and is refused, its first hop or a redirect's.
/// </summary>
public class CalendarFeedControllerTests : FunctionalTest, IClassFixture<FakeCalendarFeed>
{
    private const string Route = "/api/calendar-feed";

    private readonly RecordingLoggerProvider _logs = new();
    private readonly FakeCalendarFeed _provider;

    public CalendarFeedControllerTests(FunctionalFixture fixture, FakeCalendarFeed provider) : base(fixture)
    {
        _provider = provider;
        provider.Reset();
    }

    private WebApiHost<Program> Start()
    {
        Env.Set("MOSAIC_CALENDAR_FEED_TEST_HOSTS", "127.0.0.1");
        Env.Set("MOSAIC_CALENDAR_FEED_MAX_BYTES", "2048");
        Env.Set("MOSAIC_CALENDAR_FEED_TIMEOUT_SECONDS", "1");

        return StartServer(options =>
        {
            options.EnvironmentName = "E2E";
            options.LoggerProviders.Add(_logs);
        });
    }

    private static async Task<HttpResponseMessage> FetchAsync(WebApiHost<Program> server, string? accessToken,
        object? body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Route);
        request.Content = JsonContent.Create(body);

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return await server.Client.SendAsync(request, Token);
    }

    private static async Task<JsonElement> BodyOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)).RootElement;

    private async Task<(HttpStatusCode Status, JsonElement Body)> RefusalAsync(WebApiHost<Program> server, string address)
    {
        var token = await IssueTokenAsync(server);
        using var response = await FetchAsync(server, token, new { address });

        return (response.StatusCode, await BodyOf(response));
    }

    private static string? Reason(JsonElement body) => body.GetProperty("data").GetProperty("reason").GetString();

    private static string Error(JsonElement body) => body.GetProperty("errors")[0].GetString()!;

    private void NothingWasLogged(string address)
    {
        foreach (var entry in _logs.Entries)
        {
            Assert.False(entry.ToString().Contains(address, StringComparison.Ordinal),
                "A log entry holds a calendar's address.");
            Assert.False(entry.ToString().Contains("Stand-up", StringComparison.Ordinal),
                "A log entry holds a calendar's feed.");
        }
    }

    [FunctionalFact]
    public async Task GivenAFeedOnTheTestHost_WhenAFullDeviceFetchesIt_ThenItIsAnsweredAsItCameAndNeitherItNorItsAddressIsLogged()
    {
        // Arrange
        var server = Start();
        var token = await IssueTokenAsync(server);
        var address = _provider.At("basic.ics");

        // Act
        using var response = await FetchAsync(server, token, new { address });

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/calendar", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(FakeCalendarFeed.Feed, await response.Content.ReadAsStringAsync(Token));
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        NothingWasLogged(address);
    }

    [FunctionalFact]
    public async Task GivenThreeRedirects_WhenFetched_ThenTheFeedAtTheEndIsAnswered()
    {
        // Arrange
        var server = Start();
        var token = await IssueTokenAsync(server);

        // Act
        using var response = await FetchAsync(server, token, new { address = _provider.At("redirect/3") });

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(FakeCalendarFeed.Feed, await response.Content.ReadAsStringAsync(Token));
    }

    [FunctionalFact]
    public async Task GivenFourRedirects_WhenFetched_ThenItIsRefused502TooManyRedirects()
    {
        // Act
        var (status, body) = await RefusalAsync(Start(), _provider.At("redirect/4"));

        // Assert
        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Equal(CalendarFeedReasons.TooManyRedirects, Reason(body));
        Assert.Equal(CalendarMessages.TooManyRedirects, Error(body));
    }

    [FunctionalTheory]
    [InlineData("webcal://calendar.example/basic.ics")]
    [InlineData("ftp://127.0.0.1/basic.ics")]
    [InlineData("file:///etc/passwd")]
    [InlineData("not an address")]
    public async Task GivenAnAddressThatIsNotHttpOrHttps_WhenFetched_ThenItIsRefused400AndNothingIsFetched(string address)
    {
        // Act
        var (status, body) = await RefusalAsync(Start(), address);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(CalendarFeedReasons.AddressInvalid, Reason(body));
        Assert.Equal(CalendarMessages.AddressInvalid, Error(body));
        Assert.Equal(0, _provider.Requests);
    }

    [FunctionalFact]
    public async Task GivenAnAddressOnALoopbackOrPrivateNetwork_WhenFetched_ThenItIsRefused422AndNothingIsFetched()
    {
        // Act
        var (status, body) = await RefusalAsync(Start(), _provider.AtLocalhost("basic.ics"));

        // Assert
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal(CalendarFeedReasons.AddressNotPublic, Reason(body));
        Assert.Equal(CalendarMessages.AddressNotPublic, Error(body));
        Assert.Equal(0, _provider.Requests);
    }

    [FunctionalFact]
    public async Task GivenARedirectToALoopbackOrPrivateNetwork_WhenFetched_ThenItIsRefused422WithoutFollowingIt()
    {
        // Act
        var (status, body) = await RefusalAsync(Start(), _provider.At("to-localhost"));

        // Assert
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal(CalendarFeedReasons.AddressNotPublic, Reason(body));
        Assert.Equal(1, _provider.Requests);
    }

    [FunctionalFact]
    public async Task GivenAFeedLargerThanTheBound_WhenFetched_ThenItIsRefused502TooLarge()
    {
        // Act
        var (status, body) = await RefusalAsync(Start(), _provider.At("large.ics"));

        // Assert
        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Equal(CalendarFeedReasons.TooLarge, Reason(body));
        Assert.Equal(CalendarMessages.FeedTooLarge, Error(body));
    }

    [FunctionalFact]
    public async Task GivenAFeedSlowerThanTheBound_WhenFetched_ThenItIsRefused504TooSlow()
    {
        // Act
        var (status, body) = await RefusalAsync(Start(), _provider.At("slow.ics"));

        // Assert
        Assert.Equal(HttpStatusCode.GatewayTimeout, status);
        Assert.Equal(CalendarFeedReasons.TooSlow, Reason(body));
        Assert.Equal(CalendarMessages.FeedTooSlow, Error(body));
    }

    [FunctionalFact]
    public async Task GivenAProviderAnsweringAnError_WhenFetched_ThenItIsRefused502WithThatStatus()
    {
        // Act
        var (status, body) = await RefusalAsync(Start(), _provider.At("missing.ics"));

        // Assert
        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Equal(CalendarFeedReasons.ErrorStatus, Reason(body));
        Assert.Equal(404, body.GetProperty("data").GetProperty("status").GetInt32());
    }

    [FunctionalFact]
    public async Task GivenAnAccountThatSpentItsBudget_WhenItFetchesFromAnotherDevice_ThenItIs429WithRetryAfter()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_CALENDAR_FEED_PERMIT_LIMIT", "2");
        Env.Set("MOSAIC_RATE_LIMIT_CALENDAR_FEED_WINDOW_SECONDS", "600");
        var server = Start();
        var identity = Guid.NewGuid();
        var first = await SignInDeviceAsync(server, identity);
        var second = await SignInDeviceAsync(server, identity);
        var address = new { address = _provider.At("basic.ics") };
        using (await FetchAsync(server, first.Access.Token, address))
        { }
        using (await FetchAsync(server, first.Access.Token, address))
        { }

        // Act
        using var response = await FetchAsync(server, second.Access.Token, address);
        using var otherAccount = await FetchAsync(server, await IssueTokenAsync(server), address);

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(IdentityMessages.TooManyAttempts, Error(await BodyOf(response)));
        Assert.Equal(TimeSpan.FromSeconds(600), response.Headers.RetryAfter!.Delta);
        Assert.Equal(HttpStatusCode.OK, otherAccount.StatusCode);
        Assert.Equal(3, _provider.Requests);
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItFetchesAFeed_ThenItIsRefused403AndNothingIsFetched()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        string agentToken;

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await database.Devices.SingleAsync(x => x.PublicId == device.DeviceId, Token);
            stored.Kind = DeviceKind.Agent;
            await database.SaveChangesAsync(Token);
            agentToken = scope.ServiceProvider.GetRequiredService<IAccessTokenIssuer>()
                .Issue(new DeviceSessionIdentity(device.AccountId, device.DeviceId, DeviceKind.Agent)).Token;
        }

        // Act
        using var response = await FetchAsync(server, agentToken, new { address = _provider.At("basic.ics") });

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(CalendarMessages.AgentDeviceCannotFetch, Error(await BodyOf(response)));
        Assert.Equal(0, _provider.Requests);
    }

    [FunctionalFact]
    public async Task GivenNoAccessToken_WhenAFeedIsFetched_ThenItIsRefused401AndNothingIsFetched()
    {
        // Arrange
        var server = Start();

        // Act
        using var response = await FetchAsync(server, null, new { address = _provider.At("basic.ics") });

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, _provider.Requests);
    }

    [FunctionalFact]
    public async Task GivenABodyOverItsLimit_WhenSent_ThenItIsRefused413()
    {
        // Arrange
        var server = Start();
        var token = await IssueTokenAsync(server);
        using var request = new HttpRequestMessage(HttpMethod.Post, Route);
        request.Content = new StringContent($"{{\"address\":\"{new string('a', 20000)}\"}}", Encoding.UTF8, "application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        using var response = await server.Client.SendAsync(request, Token);

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [FunctionalFact]
    public void GivenTestHostsOutsideTheE2EEnvironment_WhenTheServerStarts_ThenItRefusesTo()
    {
        // Arrange
        Env.Set("MOSAIC_CALENDAR_FEED_TEST_HOSTS", "127.0.0.1");

        // Act
        var starting = () => StartServer(options => options.EnvironmentName = "Production");

        // Assert
        Assert.ThrowsAny<Exception>(starting);
    }
}
