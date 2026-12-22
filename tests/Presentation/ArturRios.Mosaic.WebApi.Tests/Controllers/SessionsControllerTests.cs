using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Domain.Sessions;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.WebApi.Controllers;
using ArturRios.Mosaic.WebApi.RateLimiting;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-05, end to end on the server: a device signed in on the real database renews its session through
///     <c>POST /api/sessions/renew</c>, and its access tokens are checked on a protected path, the sync hub's negotiation
///     (AF-04). Heimdall's answer to the identity check is played by <see cref="StubIdentityStatus" />.
/// </summary>
public class SessionsControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string RenewRoute = "/api/sessions/renew";
    private const string ProtectedRoute = "/hubs/sync/negotiate?negotiateVersion=1";

    private readonly RecordingLoggerProvider _logs = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly StubIdentityStatus _identities = new();

    private WebApiHost<Program> Start(bool stubIdentities = false) => StartServer(options =>
    {
        options.LoggerProviders.Add(_logs);
        options.TimeProvider = _clock;

        if (stubIdentities)
        {
            options.ConfigureServices = services =>
            {
                services.RemoveAll<IIdentityStatusChecker>();
                services.AddSingleton<IIdentityStatusChecker>(_identities);
            };
        }
    });

    private static async Task<(HttpStatusCode Status, JsonElement Body)> RenewAsync(WebApiHost<Program> server,
        object body)
    {
        var response = await server.Client.PostAsJsonAsync(RenewRoute, body, Token);
        var text = await response.Content.ReadAsStringAsync(Token);

        return (response.StatusCode, JsonDocument.Parse(text).RootElement);
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> RenewAsync(WebApiHost<Program> server,
        string? renewalToken) => RenewAsync(server, new { renewalToken });

    private static async Task<HttpStatusCode> CallProtectedAsync(WebApiHost<Program> server, string? accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ProtectedRoute);

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return (await server.Client.SendAsync(request, Token)).StatusCode;
    }

    private static List<string?> Errors(JsonElement body) =>
        [.. body.GetProperty("errors").EnumerateArray().Select(error => error.GetString())];

    private static Task<Domain.Entities.DeviceSession> SessionOfAsync(WebApiHost<Program> server, SignedInDevice device) =>
        QueryDatabaseAsync(server, database => database.DeviceSessions.AsNoTracking()
            .Include(x => x.Device)
            .SingleAsync(x => x.Device.PublicId == device.DeviceId, Token));

    private void NothingSecretWasLogged(params string[] secrets)
    {
        foreach (var entry in _logs.Entries)
        {
            foreach (var secret in secrets)
            {
                Assert.DoesNotContain(secret, entry.ToString());
            }
        }
    }

    private static void IsEnded(HttpStatusCode status, JsonElement body)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal([IdentityMessages.SessionEnded], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenASignedInDevice_WhenItRenewsItsSession_ThenItGetsNewTokensAndTheUsedOneNoLongerWorks()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        _clock.Advance(TimeSpan.FromMinutes(20));

        // Act
        var (status, body) = await RenewAsync(server, device.Renewal.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(IdentityMessages.SessionRenewed, body.GetProperty("messages")[0].GetString());
        var data = body.GetProperty("data");
        Assert.Equal(device.AccountId, data.GetProperty("accountId").GetGuid());
        Assert.Equal(device.DeviceId, data.GetProperty("deviceId").GetGuid());
        var renewal = data.GetProperty("renewalToken").GetString()!;
        var access = data.GetProperty("accessToken").GetString()!;
        Assert.NotEqual(device.Renewal.Token, renewal);
        Assert.Equal(_clock.GetUtcNow().AddMinutes(15).ToUnixTimeSeconds(),
            data.GetProperty("accessTokenExpiresAt").GetDateTimeOffset().ToUnixTimeSeconds());
        Assert.Equal(_clock.GetUtcNow().AddDays(30).ToUnixTimeSeconds(),
            data.GetProperty("renewalTokenExpiresAt").GetDateTimeOffset().ToUnixTimeSeconds());

        var session = await SessionOfAsync(server, device);
        Assert.Equal(RenewalTokens.HashOf(renewal), session.RenewalTokenHash);
        Assert.Equal(RenewalTokens.HashOf(device.Renewal.Token), session.PreviousRenewalTokenHash);
        Assert.Null(session.EndedAt);
        Assert.Equal(_clock.GetUtcNow().ToUnixTimeSeconds(), session.Device.LastActiveAt.ToUnixTimeSeconds());

        // The old access token has expired; the new one is accepted (FR-AC-12).
        Assert.Equal(HttpStatusCode.Unauthorized, await CallProtectedAsync(server, device.Access.Token));
        Assert.Equal(HttpStatusCode.OK, await CallProtectedAsync(server, access));
        NothingSecretWasLogged(device.Renewal.Token, renewal, access);
    }

    [FunctionalFact]
    public async Task GivenOneAddressThatSpentItsRenewalBudget_WhenItRenewsAgain_ThenItIs429WithRetryAfterAndTheSignInBudgetIsUntouched()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_RENEWAL_PERMIT_LIMIT", "2");
        Env.Set("MOSAIC_RATE_LIMIT_RENEWAL_WINDOW_SECONDS", "60");
        Env.Set("MOSAIC_RATE_LIMIT_ADDRESS_PERMIT_LIMIT", "1");
        var server = Start();
        await RenewAsync(server, "an-unknown-renewal-token-0123456789abcdefgh");
        await RenewAsync(server, "another-unknown-renewal-token-0123456789abcd");

        // Act
        var response = await server.Client.PostAsJsonAsync(RenewRoute,
            new { renewalToken = "a-third-unknown-renewal-token-0123456789abc" }, Token);
        var recovery = await server.Client.PostAsJsonAsync("/api/auth/password-recovery",
            new { email = "someone@example.test" }, Token);

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(60), response.Headers.RetryAfter!.Delta);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)).RootElement;
        Assert.Equal([RateLimitingConfiguration.TooManyRequests], Errors(body));
        Assert.NotEqual(HttpStatusCode.TooManyRequests, recovery.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenOneSessionThatSpentItsRenewalBudget_WhenItRenewsAgain_ThenItIs429WithRetryAfterAndRenewsOnceTheWindowEnds()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_SESSION_PERMIT_LIMIT", "2");
        Env.Set("MOSAIC_RATE_LIMIT_SESSION_WINDOW_SECONDS", "60");
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var (_, first) = await RenewAsync(server, device.Renewal.Token);
        var (_, second) = await RenewAsync(server,
            first.GetProperty("data").GetProperty("renewalToken").GetString());
        var current = second.GetProperty("data").GetProperty("renewalToken").GetString()!;

        // Act
        var response = await server.Client.PostAsJsonAsync(RenewRoute, new { renewalToken = current }, Token);
        var refusedSession = await SessionOfAsync(server, device);
        _clock.Advance(TimeSpan.FromSeconds(60));
        var (laterStatus, _) = await RenewAsync(server, current);

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(60), response.Headers.RetryAfter!.Delta);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)).RootElement;
        Assert.Equal([IdentityMessages.TooManyAttempts], Errors(body));
        Assert.Null(refusedSession.EndedAt);
        Assert.Equal(RenewalTokens.HashOf(current), refusedSession.RenewalTokenHash);
        Assert.Equal(HttpStatusCode.OK, laterStatus);
        NothingSecretWasLogged(device.Renewal.Token, current);
    }

    [FunctionalFact]
    public async Task GivenARenewedSession_WhenItIsRenewedAgainWithTheNewToken_ThenItRenewsEachTime()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var (_, first) = await RenewAsync(server, device.Renewal.Token);

        // Act
        var (status, second) = await RenewAsync(server,
            first.GetProperty("data").GetProperty("renewalToken").GetString());

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        var session = await SessionOfAsync(server, device);
        Assert.Equal(RenewalTokens.HashOf(second.GetProperty("data").GetProperty("renewalToken").GetString()!),
            session.RenewalTokenHash);
    }

    [FunctionalFact]
    public async Task GivenAnAlreadyUsedRenewalToken_WhenItIsPresentedAgain_ThenTheSessionEndsAndNoneOfItsTokensWork_AF01()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var (_, renewed) = await RenewAsync(server, device.Renewal.Token);
        var data = renewed.GetProperty("data");

        // Act
        var (status, body) = await RenewAsync(server, device.Renewal.Token);

        // Assert
        IsEnded(status, body);
        Assert.NotNull((await SessionOfAsync(server, device)).EndedAt);
        var (afterwards, afterwardsBody) = await RenewAsync(server, data.GetProperty("renewalToken").GetString());
        IsEnded(afterwards, afterwardsBody);
        Assert.Equal(HttpStatusCode.Unauthorized,
            await CallProtectedAsync(server, data.GetProperty("accessToken").GetString()));
        NothingSecretWasLogged(device.Renewal.Token);
    }

    [FunctionalTheory]
    [InlineData("a-token-nobody-was-ever-given-0123456789abc")]
    [InlineData("")]
    public async Task GivenAnUnknownRenewalToken_WhenItIsPresented_ThenItIsRefusedAndNoSessionEnds_AF01(string token)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, body) = await RenewAsync(server, token);

        // Assert
        IsEnded(status, body);
        Assert.Null((await SessionOfAsync(server, device)).EndedAt);
        Assert.Equal(HttpStatusCode.OK, await CallProtectedAsync(server, device.Access.Token));
    }

    [FunctionalFact]
    public async Task GivenNoBody_WhenARenewalIsSent_ThenItIsRefusedAsAnUnknownToken()
    {
        // Arrange
        var server = Start();

        // Act
        var response = await server.Client.PostAsync(RenewRoute,
            new StringContent("null", System.Text.Encoding.UTF8, "application/json"), Token);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenAnExpiredRenewalToken_WhenItIsPresented_ThenTheSessionEnds_AF01()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        _clock.Advance(TimeSpan.FromDays(30));

        // Act
        var (status, body) = await RenewAsync(server, device.Renewal.Token);

        // Assert
        IsEnded(status, body);
        Assert.NotNull((await SessionOfAsync(server, device)).EndedAt);
    }

    [FunctionalFact]
    public async Task GivenHeimdallReportingTheIdentityGone_WhenTheSessionIsRenewed_ThenItEnds_AF02()
    {
        // Arrange
        _identities.Status = IdentityStatus.Gone;
        var server = Start(stubIdentities: true);
        var identity = Guid.NewGuid();
        var device = await SignInDeviceAsync(server, identity);

        // Act
        var (status, body) = await RenewAsync(server, device.Renewal.Token);

        // Assert
        IsEnded(status, body);
        Assert.Equal([identity], _identities.Asked);
        Assert.NotNull((await SessionOfAsync(server, device)).EndedAt);
        Assert.Equal(HttpStatusCode.Unauthorized, await CallProtectedAsync(server, device.Access.Token));
        NothingSecretWasLogged(identity.ToString());
    }

    [FunctionalFact]
    public async Task GivenHeimdallUnavailable_WhenTheSessionIsRenewed_ThenItIs503AndTheSessionStillRenewsLater_AF03()
    {
        // Arrange
        _identities.Status = IdentityStatus.Unavailable;
        var server = Start(stubIdentities: true);
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, body) = await RenewAsync(server, device.Renewal.Token);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal([IdentityMessages.RenewalUnavailable], Errors(body));
        var session = await SessionOfAsync(server, device);
        Assert.Null(session.EndedAt);
        Assert.Equal(RenewalTokens.HashOf(device.Renewal.Token), session.RenewalTokenHash);

        _identities.Status = IdentityStatus.Active;
        var (retried, _) = await RenewAsync(server, device.Renewal.Token);
        Assert.Equal(HttpStatusCode.OK, retried);
    }

    [FunctionalFact]
    public async Task GivenTheServersOwnChecker_WhenTheSessionIsRenewed_ThenHeimdallIsNotAskedAndItRenews()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, _) = await RenewAsync(server, device.Renewal.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(Fixture.Heimdall.Requests);
    }

    [FunctionalFact]
    public async Task GivenTwoRenewalsWithTheSameTokenAtOnce_WhenBothArrive_ThenOneRenewsAndTheOtherEndsTheSession()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var results = await Task.WhenAll(
            RenewAsync(server, device.Renewal.Token),
            RenewAsync(server, device.Renewal.Token));

        // Assert
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Unauthorized],
            results.Select(result => result.Status).Order());
        Assert.NotNull((await SessionOfAsync(server, device)).EndedAt);
    }

    [FunctionalFact]
    public async Task GivenABodyOverTheLimit_WhenARenewalIsSent_ThenItIsRefused413()
    {
        // Arrange
        var server = Start();
        var content = new StringContent(
            JsonSerializer.Serialize(new { renewalToken = new string('a', AuthController.MaximumBodyBytes) }),
            System.Text.Encoding.UTF8, "application/json");

        // Act
        var response = await server.Client.PostAsync(RenewRoute, content, Token);

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenNoAccessToken_WhenAProtectedPathIsRequested_ThenItIs401_AF04()
    {
        // Arrange
        var server = Start();

        // Act
        var status = await CallProtectedAsync(server, null);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [FunctionalFact]
    public async Task GivenAnAccessTokenOfAnEndedSession_WhenAProtectedPathIsRequested_ThenItIs401BeforeItExpires_AF04()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await QueryDatabaseAsync(server, database => database.DeviceSessions
            .Where(x => x.Device.PublicId == device.DeviceId)
            .ExecuteUpdateAsync(x => x.SetProperty(session => session.EndedAt, _clock.GetUtcNow()), Token));

        // Act
        var status = await CallProtectedAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [FunctionalFact]
    public async Task GivenAnAccessTokenOfADeviceThatIsGone_WhenAProtectedPathIsRequested_ThenItIs401_AF04()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await QueryDatabaseAsync(server, database => database.Devices
            .Where(x => x.PublicId == device.DeviceId)
            .ExecuteDeleteAsync(Token));

        // Act
        var status = await CallProtectedAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [FunctionalFact]
    public async Task GivenAnExpiredAccessToken_WhenAProtectedPathIsRequested_ThenItIs401_AF04()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        _clock.Advance(TimeSpan.FromMinutes(16));

        // Act
        var status = await CallProtectedAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    /// <summary>Heimdall's answer to the identity check, as a test sets it, and the identities it was asked about.</summary>
    private sealed class StubIdentityStatus : IIdentityStatusChecker
    {
        public IdentityStatus Status { get; set; } = IdentityStatus.Active;

        public List<Guid> Asked { get; } = [];

        public Task<IdentityStatus> CheckAsync(Guid identityId, CancellationToken cancellationToken)
        {
            lock (Asked)
            {
                Asked.Add(identityId);
            }

            return Task.FromResult(Status);
        }
    }
}
