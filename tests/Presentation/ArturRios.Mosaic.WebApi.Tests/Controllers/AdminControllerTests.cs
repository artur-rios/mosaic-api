using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Jobs;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.WebApi.Hubs;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using static ArturRios.Mosaic.WebApi.Tests.Support.ItemRequests;
using static ArturRios.Mosaic.WebApi.Tests.Support.MonetaEvents;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-77 end to end on the server: the Owner signs a device in as the server's owner through the fake Heimdall
///     (<c>owner: true</c>, no scope), and with it, re-authenticating on every request, grants a plan to the account an
///     email names and removes it. The account's devices are told, uploads follow the grant, and a grant past its end
///     ends through UC-76's job (AF-04). Callers who are not the Owner, whatever Heimdall answers for them, change nothing.
/// </summary>
public class AdminControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string GrantRoute = "/api/admin/grants";
    private const string RemovalRoute = "/api/admin/grants/removal";
    private const string SignInRoute = "/api/auth/login";
    private const string RecoveryRoute = "/api/auth/password-recovery";
    private const string Password = "correct horse battery staple";

    private static readonly string s_key = Convert.ToBase64String(Enumerable.Repeat((byte)5, 32).ToArray());

    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly RecordingLoggerProvider _logs = new();

    private FakeHeimdall Heimdall => Fixture.Heimdall;

    private WebApiHost<Program> Start(bool payments = true)
    {
        if (payments)
        {
            foreach (var (name, value) in FunctionalFixture.PaymentsOn())
            {
                Env.Set(name, value);
            }
        }

        // The server's clock runs half a minute ahead of the fake Heimdall's, which signs its tokens on the real one: a
        // token is never read before it was issued, and one that lasts a second is read expired.
        _clock.SetUtcNow(DateTimeOffset.UtcNow.AddSeconds(30));

        return StartServer(options =>
        {
            options.TimeProvider = _clock;
            options.LoggerProviders.Add(_logs);
        });
    }

    private static string NewEmail(string who) => $"{who}.{Guid.NewGuid():N}@example.com";

    /// <summary>A device signed in through the server: its tokens and its account's identifier.</summary>
    private sealed record Session(string AccessToken, Guid AccountId, Guid DeviceId);

    private static Dictionary<string, object?> Device() => new()
    {
        ["name"] = "Owner's laptop",
        ["platform"] = "Linux",
        ["client"] = "Cli",
        ["encryptionPublicKey"] = s_key,
        ["signingPublicKey"] = s_key
    };

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(WebApiHost<Program> server,
        string route, string? accessToken, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route);
        request.Content = JsonContent.Create(body);

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        var response = await server.Client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);

        if (route.StartsWith("/api/admin", StringComparison.Ordinal) && response.StatusCode != HttpStatusCode.Unauthorized)
        {
            Assert.True(response.Headers.CacheControl?.NoStore);
        }

        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static Session SessionOf(JsonElement body)
    {
        var data = body.GetProperty("data");

        return new Session(data.GetProperty("accessToken").GetString()!, data.GetProperty("accountId").GetGuid(),
            data.GetProperty("deviceId").GetGuid());
    }

    /// <summary>Signs a device in through <c>/api/auth/login</c>, as the owner with <paramref name="owner" />.</summary>
    private static async Task<Session> SignInAsync(WebApiHost<Program> server, string email, bool owner = false)
    {
        var (status, body) = await PostAsync(server, SignInRoute, null, new Dictionary<string, object?>
        {
            ["email"] = email,
            ["password"] = Password,
            ["owner"] = owner,
            ["device"] = Device()
        });
        Assert.Equal(HttpStatusCode.OK, status);

        return SessionOf(body);
    }

    /// <summary>The Owner, signed in as the server's owner.</summary>
    private async Task<(Session Session, string Email, Guid Identity)> OwnerAsync(WebApiHost<Program> server)
    {
        var email = NewEmail("owner");
        var identity = Heimdall.AddAdmin(email, Password);

        return (await SignInAsync(server, email, owner: true), email, identity);
    }

    /// <summary>A User of Mosaic's scope, signed in, with the email their account keeps.</summary>
    private async Task<(Session Session, string Email, Guid Identity)> UserAsync(WebApiHost<Program> server)
    {
        var email = NewEmail("grace");
        var identity = Heimdall.AddPerson(email, Password);

        return (await SignInAsync(server, email), email, identity);
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> GrantAsync(WebApiHost<Program> server, string? token,
        string email, string plan = "SyncPlus", DateTimeOffset? endsAt = null, string? password = Password) =>
        PostAsync(server, GrantRoute, token, new Dictionary<string, object?>
        {
            ["email"] = email,
            ["plan"] = plan,
            ["endsAt"] = endsAt,
            ["password"] = password
        });

    private static Task<(HttpStatusCode Status, JsonElement Body)> RemoveAsync(WebApiHost<Program> server, string? token,
        string email) =>
        PostAsync(server, RemovalRoute, token, new Dictionary<string, object?> { ["email"] = email, ["password"] = Password });

    private static string? RefusalOf(JsonElement body) =>
        body.GetProperty("data").ValueKind == JsonValueKind.Object
        && body.GetProperty("data").TryGetProperty("refusal", out var refusal)
        && refusal.ValueKind == JsonValueKind.Object
            ? refusal.GetProperty("code").GetString()
            : null;

    private static async Task<JsonElement> ReadSubscriptionAsync(WebApiHost<Program> server, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/subscription");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await server.Client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)).RootElement.GetProperty("data")
            .GetProperty("subscription").Clone();
    }

    private static async Task<JsonElement> ReadAccountPlanAsync(WebApiHost<Program> server, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/accounts/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await server.Client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)).RootElement.GetProperty("data")
            .GetProperty("plan").Clone();
    }

    private static Task<Domain.Entities.Subscription?> SubscriptionOfAsync(WebApiHost<Program> server, Guid accountId) =>
        QueryDatabaseAsync(server, database => database.Subscriptions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Account.PublicId == accountId, Token));

    private static Task<Domain.Entities.Account> AccountOfAsync(WebApiHost<Program> server, Guid accountId) =>
        QueryDatabaseAsync(server, database => database.Accounts.AsNoTracking()
            .SingleAsync(x => x.PublicId == accountId, Token));

    private void NothingIdentifyingWasLogged(params string[] values) =>
        Assert.All(_logs.Entries, entry =>
        {
            foreach (var value in values.Append(Password))
            {
                Assert.DoesNotContain(value, entry.ToString(), StringComparison.OrdinalIgnoreCase);
            }
        });

    private static async Task<HubConnection> ListenAsync(WebApiHost<Program> server, Session session,
        List<JsonElement> told)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.Server.BaseAddress, SyncHub.Path), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(session.AccessToken);
            })
            .Build();
        connection.On<JsonElement>(SyncHubLiveConnections.SubscriptionChanged, payload =>
        {
            lock (told)
            {
                told.Add(payload);
            }
        });
        await connection.StartAsync(Token);

        var connections = server.Services.GetRequiredService<SyncHubConnections>();
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline && connections.Of(session.AccountId).Count < 1)
        {
            await Task.Delay(50, Token);
        }

        Assert.Single(connections.Of(session.AccountId));

        return connection;
    }

    private static async Task<JsonElement> WaitForAsync(List<JsonElement> told, int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline)
        {
            lock (told)
            {
                if (told.Count >= count)
                {
                    return told[count - 1];
                }
            }

            await Task.Delay(50, Token);
        }

        throw new TimeoutException("SubscriptionChanged was not announced.");
    }

    [FunctionalFact]
    public async Task GivenTheOwner_WhenAPlanIsGrantedToAUsersEmail_ThenTheirDevicesAreToldAndUploadsAreAccepted()
    {
        // Arrange
        var server = Start();
        var (owner, ownerEmail, _) = await OwnerAsync(server);
        var (user, email, _) = await UserAsync(server);
        var key = await ContentKeyAsync(server, user.DeviceId);
        Assert.Equal(HttpStatusCode.PaymentRequired,
            (await UploadAsync(server, user.AccessToken, Guid.NewGuid(), [1, 2, 3], key)).Status);
        var told = new List<JsonElement>();
        await using var connection = await ListenAsync(server, user, told);
        var endsAt = new DateTimeOffset(2099, 12, 31, 0, 0, 0, TimeSpan.Zero);

        // Act
        var (status, body) = await GrantAsync(server, owner.AccessToken, email.ToUpperInvariant(), endsAt: endsAt);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        var data = body.GetProperty("data");
        Assert.Equal("None", data.GetProperty("replaced").GetString());
        Assert.Equal("Grant", data.GetProperty("subscription").GetProperty("source").GetString());
        var announced = await WaitForAsync(told, 1);
        await connection.StopAsync(Token);
        Assert.Equal("Grant", announced.GetProperty("subscription").GetProperty("source").GetString());
        Assert.Equal("SyncPlus", announced.GetProperty("subscription").GetProperty("plan").GetString());
        var subscription = await ReadSubscriptionAsync(server, user.AccessToken);
        Assert.Equal("Grant", subscription.GetProperty("source").GetString());
        Assert.Equal("Active", subscription.GetProperty("status").GetString());
        Assert.True(subscription.GetProperty("active").GetBoolean());
        Assert.Equal(endsAt, subscription.GetProperty("currentPeriodEndsAt").GetDateTimeOffset());
        Assert.Equal(HttpStatusCode.OK,
            (await UploadAsync(server, user.AccessToken, Guid.NewGuid(), [1, 2, 3], key)).Status);
        var request = Heimdall.Requests.Last(x => x.Path == SignInRoute);
        Assert.False(request.Body.TryGetProperty("scopeId", out _));
        Assert.Equal(ownerEmail, request.Body.GetProperty("email").GetString());
        Assert.Contains(_logs.Entries, entry => entry.ToString().Contains("The owner granted SyncPlus to an account"));
        NothingIdentifyingWasLogged(email, ownerEmail, user.AccountId.ToString(), owner.AccountId.ToString());
    }

    [FunctionalFact]
    public async Task GivenAGrant_WhenItIsRemoved_ThenItEndsWithTheVaultDatedUploadsStopAndASecondRemovalHasNoGrant()
    {
        // Arrange
        var server = Start();
        var (owner, _, _) = await OwnerAsync(server);
        var (user, email, _) = await UserAsync(server);
        var key = await ContentKeyAsync(server, user.DeviceId);
        Assert.Equal(HttpStatusCode.OK, (await GrantAsync(server, owner.AccessToken, email)).Status);

        // Act
        var (status, body) = await RemoveAsync(server, owner.AccessToken, email);
        var (again, againBody) = await RemoveAsync(server, owner.AccessToken, email);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        var deletesAt = body.GetProperty("data").GetProperty("vaultDeletesAt").GetDateTimeOffset();
        Assert.Equal(_clock.GetUtcNow().AddDays(30).ToUnixTimeSeconds(), deletesAt.ToUnixTimeSeconds());
        Assert.Equal("Ended", (await ReadSubscriptionAsync(server, user.AccessToken)).GetProperty("status").GetString());
        Assert.Equal(deletesAt.ToUnixTimeSeconds(),
            (await AccountOfAsync(server, user.AccountId)).VaultDeletesAt!.Value.ToUnixTimeSeconds());
        Assert.Equal(HttpStatusCode.PaymentRequired,
            (await UploadAsync(server, user.AccessToken, Guid.NewGuid(), [1, 2, 3], key)).Status);
        Assert.Equal(HttpStatusCode.Conflict, again);
        Assert.Equal("no-grant", RefusalOf(againBody));
    }

    [FunctionalFact]
    public async Task GivenAGrantRemoved_WhenAPlanIsGrantedAgain_ThenItReplacesTheEndedGrantAndTheVaultIsKept()
    {
        // Arrange
        var server = Start();
        var (owner, _, _) = await OwnerAsync(server);
        var (user, email, _) = await UserAsync(server);
        await GrantAsync(server, owner.AccessToken, email, "Sync");
        await RemoveAsync(server, owner.AccessToken, email);

        // Act
        var (status, body) = await GrantAsync(server, owner.AccessToken, email, "SyncPro");

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Grant", body.GetProperty("data").GetProperty("replaced").GetString());
        var subscription = await SubscriptionOfAsync(server, user.AccountId);
        Assert.Equal(Plan.SyncPro, subscription!.Plan);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Null(subscription.CurrentPeriodEndsAt);
        Assert.Null((await AccountOfAsync(server, user.AccountId)).VaultDeletesAt);
    }

    [FunctionalFact]
    public async Task GivenTheOwner_WhenAPlanIsGrantedToTheirOwnAccount_ThenTheyHaveItAndTheirAccountSaysItIsGranted()
    {
        // Arrange
        var server = Start();
        var (owner, ownerEmail, _) = await OwnerAsync(server);

        // Act
        var (status, _) = await GrantAsync(server, owner.AccessToken, ownerEmail, "SyncPro");

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Grant", (await ReadSubscriptionAsync(server, owner.AccessToken)).GetProperty("source").GetString());
        var plan = await ReadAccountPlanAsync(server, owner.AccessToken);
        Assert.Equal("SyncPro", plan.GetProperty("plan").GetString());
        Assert.Equal(JsonValueKind.Null, plan.GetProperty("renewsAt").ValueKind);
        Assert.True(plan.GetProperty("granted").GetBoolean());
    }

    [FunctionalFact]
    public async Task GivenAPaidSubscriptionThatAcceptsUploads_WhenAPlanIsGranted_ThenItMustBeCancelledFirst()
    {
        // Arrange
        var server = Start();
        var (owner, _, _) = await OwnerAsync(server);
        var (user, email, _) = await UserAsync(server);
        var paidAt = _clock.GetUtcNow().AddSeconds(-30);
        var subscriptionId = NewId("sub");
        Assert.Equal(HttpStatusCode.OK, (await MonetaEvents.PostAsync(server,
            Envelope("subscription.created", Subscription(subscriptionId, user.AccountId,
                periodEndsAt: paidAt.AddMonths(1)), paidAt.AddSeconds(1)), _clock.GetUtcNow(), Token)).StatusCode);

        // Act
        var (status, body) = await GrantAsync(server, owner.AccessToken, email);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("paid-subscription-live", RefusalOf(body));
        Assert.Contains("cancelled", body.GetProperty("errors")[0].GetString());
        Assert.Equal(SubscriptionSource.Paid, (await SubscriptionOfAsync(server, user.AccountId))!.Source);
    }

    [FunctionalFact]
    public async Task GivenAGrantUntilADate_WhenTheDatePassesAndTheDailyJobRuns_ThenItEndsAsAnySubscriptionEnds()
    {
        // Arrange
        var server = Start();
        var (owner, _, _) = await OwnerAsync(server);
        var (user, email, _) = await UserAsync(server);
        var endsAt = _clock.GetUtcNow().AddDays(2);
        Assert.Equal(HttpStatusCode.OK, (await GrantAsync(server, owner.AccessToken, email, endsAt: endsAt)).Status);

        // Act
        _clock.SetUtcNow(endsAt.AddHours(1));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetServices<IDailyJob>().Single(job => job.Name == "subscription-end")
                .RunAsync(Token);
        }

        // Assert
        var subscription = await SubscriptionOfAsync(server, user.AccountId);
        Assert.Equal(SubscriptionStatus.Ended, subscription!.Status);
        Assert.Equal(endsAt.ToUnixTimeSeconds(), subscription.CurrentPeriodEndsAt!.Value.ToUnixTimeSeconds());
        Assert.Equal(endsAt.AddDays(30).ToUnixTimeSeconds(),
            (await AccountOfAsync(server, user.AccountId)).VaultDeletesAt!.Value.ToUnixTimeSeconds());
    }

    [FunctionalFact]
    public async Task GivenTheOwnerWithTwoFactor_WhenAPlanIsGranted_ThenTheChallengeIsAnsweredOnTheSameEndpoint()
    {
        // Arrange
        var server = Start();
        var ownerEmail = NewEmail("owner");
        Heimdall.AddAdmin(ownerEmail, Password, twoFactor: true);
        var (_, challenge) = await PostAsync(server, SignInRoute, null, new Dictionary<string, object?>
        {
            ["email"] = ownerEmail,
            ["password"] = Password,
            ["owner"] = true,
            ["device"] = Device()
        });
        var (signedIn, session) = await PostAsync(server, "/api/auth/2fa/verify", null, new Dictionary<string, object?>
        {
            ["challengeToken"] = challenge.GetProperty("data").GetProperty("challengeToken").GetString(),
            ["code"] = FakeHeimdall.TwoFactorCode,
            ["owner"] = true,
            ["device"] = Device()
        });
        Assert.Equal(HttpStatusCode.OK, signedIn);
        var owner = SessionOf(session);
        var (user, email, _) = await UserAsync(server);

        // Act
        var (asked, askedBody) = await GrantAsync(server, owner.AccessToken, email);
        var (granted, _) = await PostAsync(server, GrantRoute, owner.AccessToken, new Dictionary<string, object?>
        {
            ["email"] = email,
            ["plan"] = "Sync",
            ["challengeToken"] = askedBody.GetProperty("data").GetProperty("challengeToken").GetString(),
            ["code"] = FakeHeimdall.TwoFactorCode
        });

        // Assert
        Assert.Equal(HttpStatusCode.OK, asked);
        Assert.True(askedBody.GetProperty("data").GetProperty("requiresTwoFactor").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, granted);
        Assert.Equal(Plan.Sync, (await SubscriptionOfAsync(server, user.AccountId))!.Plan);
    }

    [FunctionalFact]
    public async Task GivenAnEmailNoAccountHas_WhenAPlanIsGranted_ThenItIsNotFoundAndNothingMoreIsSaid()
    {
        // Arrange
        var server = Start();
        var (owner, _, _) = await OwnerAsync(server);

        // Act
        var (status, body) = await GrantAsync(server, owner.AccessToken, NewEmail("nobody"));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("account-not-found", RefusalOf(body));
        Assert.Equal([AdminMessages.AccountNotFound],
            body.GetProperty("errors").EnumerateArray().Select(error => error.GetString()));
    }

    [FunctionalFact]
    public async Task GivenAUsersDevice_WhenAPlanIsGranted_ThenTheirAdministratorSignInIsRefusedAndNothingChanges()
    {
        // Arrange: a User whose email names no administrator, and one whose email is also another identity's, an
        // administrator's of Mosaic's scope with the same password, whom the account does not belong to.
        var server = Start();
        var (target, email, _) = await UserAsync(server);
        var (plain, _, _) = await UserAsync(server);
        var twinEmail = NewEmail("twin");
        Heimdall.AddPerson(twinEmail, Password);
        var twin = await SignInAsync(server, twinEmail);
        Heimdall.AddAdmin(twinEmail, Password);

        // Act
        var (plainStatus, plainBody) = await GrantAsync(server, plain.AccessToken, email);
        var (twinStatus, twinBody) = await GrantAsync(server, twin.AccessToken, email);
        var (removalStatus, removalBody) = await RemoveAsync(server, twin.AccessToken, email);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, plainStatus);
        Assert.Equal("credentials-wrong", RefusalOf(plainBody));
        Assert.Equal(HttpStatusCode.Forbidden, twinStatus);
        Assert.Equal("not-owner", RefusalOf(twinBody));
        Assert.Equal(HttpStatusCode.Forbidden, removalStatus);
        Assert.Equal("not-owner", RefusalOf(removalBody));
        Assert.Null(await SubscriptionOfAsync(server, target.AccountId));
    }

    public static TheoryData<string, HttpStatusCode, string> WrongTokens() => new()
    {
        { "user", HttpStatusCode.Forbidden, "not-owner" },
        { "other-scope", HttpStatusCode.Forbidden, "not-owner" },
        { "system", HttpStatusCode.Forbidden, "not-owner" },
        { "forged", HttpStatusCode.ServiceUnavailable, "grant-unavailable" },
        { "expired", HttpStatusCode.ServiceUnavailable, "grant-unavailable" }
    };

    [FunctionalTheory]
    [MemberData(nameof(WrongTokens))]
    public async Task GivenHeimdallAnswersTheOwnersPasswordWithATokenThatIsNotTheOwners_WhenAPlanIsGranted_ThenNothingIsGranted(
        string kind, HttpStatusCode expected, string code)
    {
        // Arrange
        var server = Start();
        var (owner, _, identity) = await OwnerAsync(server);
        var (user, email, _) = await UserAsync(server);
        var token = kind switch
        {
            "user" => Heimdall.SignToken(FakeHeimdall.UserClaims(identity)),
            "other-scope" => Heimdall.SignToken(FakeHeimdall.ScopeAdminClaims(identity, Guid.NewGuid())),
            "system" => Heimdall.SignToken(new Dictionary<string, string> { ["id"] = identity.ToString(), ["role"] = "1" }),
            "forged" => FakeHeimdall.ForgedToken(FakeHeimdall.ScopeAdminClaims(identity, FakeHeimdall.ScopeId)),
            _ => Heimdall.ExpiredToken(FakeHeimdall.ScopeAdminClaims(identity, FakeHeimdall.ScopeId))
        };
        Heimdall.SignInAnswer = () => FakeHeimdall.Data(new
        {
            token,
            expiresAt = DateTimeOffset.UtcNow.AddHours(1),
            emailVerified = true,
            requiresTwoFactor = false,
            challengeToken = (string?)null,
            availableMethods = Array.Empty<string>(),
            processingRestricted = false
        });

        // Act
        var (status, body) = await GrantAsync(server, owner.AccessToken, email);

        // Assert
        Assert.Equal(expected, status);
        Assert.Equal(code, RefusalOf(body));
        Assert.Null(await SubscriptionOfAsync(server, user.AccountId));
        NothingIdentifyingWasLogged(email, identity.ToString(), token);
    }

    [FunctionalFact]
    public async Task GivenTheOwnersWrongPassword_WhenAPlanIsGranted_ThenItIsForbiddenNotUnauthorized()
    {
        // Arrange
        var server = Start();
        var (owner, _, _) = await OwnerAsync(server);
        var (_, email, _) = await UserAsync(server);

        // Act
        var (status, body) = await GrantAsync(server, owner.AccessToken, email, password: "not the password");

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("credentials-wrong", RefusalOf(body));
    }

    [FunctionalFact]
    public async Task GivenAnAgentDeviceOfTheOwnersAccount_WhenAPlanIsGranted_ThenItIsRefusedBeforeHeimdallIsAsked()
    {
        // Arrange
        var server = Start();
        var (owner, _, _) = await OwnerAsync(server);
        var (_, email, _) = await UserAsync(server);
        string agentToken;

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await database.Devices.SingleAsync(x => x.PublicId == owner.DeviceId, Token);
            stored.Kind = DeviceKind.Agent;
            await database.SaveChangesAsync(Token);
            agentToken = scope.ServiceProvider.GetRequiredService<IAccessTokenIssuer>()
                .Issue(new DeviceSessionIdentity(owner.AccountId, owner.DeviceId, DeviceKind.Agent)).Token;
        }

        var signIns = Heimdall.RequestsTo(SignInRoute);

        // Act
        var (status, body) = await GrantAsync(server, agentToken, email);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("agent-device-refused", RefusalOf(body));
        Assert.Equal(signIns, Heimdall.RequestsTo(SignInRoute));
    }

    [FunctionalFact]
    public async Task GivenNoAccessToken_WhenAPlanIsGrantedOrRemoved_ThenItIsUnauthorized()
    {
        // Arrange
        var server = Start();

        // Act
        var (grant, _) = await GrantAsync(server, null, NewEmail("grace"));
        var (removal, _) = await RemoveAsync(server, null, NewEmail("grace"));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, grant);
        Assert.Equal(HttpStatusCode.Unauthorized, removal);
    }

    [FunctionalFact]
    public async Task GivenPaymentsOff_WhenAPlanIsGranted_ThenThereIsNothingToGrant()
    {
        // Arrange
        var server = Start(payments: false);
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, _) = await GrantAsync(server, device.Access.Token, NewEmail("grace"));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    [FunctionalTheory]
    [InlineData("Platinum", "plan-invalid")]
    [InlineData("SyncPlus", "grant-end-past")]
    public async Task GivenAPlanOrEndThatCannotBeGranted_WhenGranted_ThenItIsABadRequest(string plan, string code)
    {
        // Arrange
        var server = Start();
        var (owner, _, _) = await OwnerAsync(server);

        // Act
        var (status, body) = await GrantAsync(server, owner.AccessToken, NewEmail("grace"), plan,
            _clock.GetUtcNow().AddDays(-1));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(code, RefusalOf(body));
    }

    [FunctionalTheory]
    [InlineData(AdminKind.OtherScope)]
    [InlineData(AdminKind.System)]
    public async Task GivenAnAdministratorWhoIsNotMosaicsOwner_WhenSigningInAsTheOwner_ThenTheCredentialsAreWrong(
        AdminKind kind)
    {
        // Arrange
        var server = Start();
        var email = NewEmail("admin");
        Heimdall.AddAdmin(email, Password, kind);

        // Act
        var (status, body) = await PostAsync(server, SignInRoute, null, new Dictionary<string, object?>
        {
            ["email"] = email,
            ["password"] = Password,
            ["owner"] = true,
            ["device"] = Device()
        });

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal([IdentityMessages.CredentialsWrong],
            body.GetProperty("errors").EnumerateArray().Select(error => error.GetString()));
        Assert.Contains(_logs.Entries, entry => entry.ToString().Contains("not a Scope Admin of Mosaic's scope"));
        NothingIdentifyingWasLogged(email);
    }

    [FunctionalFact]
    public async Task GivenTheOwnersEmail_WhenSigningInWithoutChoosingTheOwner_ThenItIsNeverTriedAsTheOwners()
    {
        // Arrange
        var server = Start();
        var email = NewEmail("owner");
        Heimdall.AddAdmin(email, Password);

        // Act
        var (status, _) = await PostAsync(server, SignInRoute, null, new Dictionary<string, object?>
        {
            ["email"] = email,
            ["password"] = Password,
            ["device"] = Device()
        });

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.All(Heimdall.Requests.Where(x => x.Path == SignInRoute && x.Body.GetProperty("email").GetString() == email),
            request => Assert.True(request.Body.TryGetProperty("scopeId", out _)));
    }

    [FunctionalFact]
    public async Task GivenTheOwnersEmail_WhenARecoveryIsAskedForAsTheOwner_ThenHeimdallIsAskedForMosaicsScopeAdminAndMailsTheAppsLink()
    {
        // Arrange
        var server = Start();
        var email = NewEmail("owner");
        Heimdall.AddAdmin(email, Password);

        // Act
        var (status, body) = await PostAsync(server, RecoveryRoute, null,
            new Dictionary<string, object?> { ["email"] = email, ["owner"] = true });

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal([IdentityMessages.PasswordResetRequested],
            body.GetProperty("messages").EnumerateArray().Select(message => message.GetString()));
        var sent = Heimdall.Requests.Single(x => x.Path == RecoveryRoute).Body;
        Assert.Equal(email, sent.GetProperty("email").GetString());
        Assert.Equal(FakeHeimdall.ScopeId, sent.GetProperty("scopeId").GetGuid());
        Assert.True(sent.GetProperty("scopeAdmin").GetBoolean());
        Assert.Equal(3, sent.EnumerateObject().Count());
        Assert.NotNull(Heimdall.MailedResetToken(email));
        Assert.False(Heimdall.MailedAdminReset(email));
        NothingIdentifyingWasLogged(email);
    }

    [FunctionalFact]
    public async Task GivenTheOwnersMailedLink_WhenTheNewPasswordIsSetThroughMosaic_ThenTheOwnerSignsInWithIt()
    {
        // Arrange
        var server = Start();
        var email = NewEmail("owner");
        Heimdall.AddAdmin(email, "the forgotten password");
        await PostAsync(server, RecoveryRoute, null,
            new Dictionary<string, object?> { ["email"] = email, ["owner"] = true });
        var token = Heimdall.MailedResetToken(email);

        // Act
        var (status, _) = await PostAsync(server, "/api/auth/password-reset", null,
            new Dictionary<string, object?> { ["token"] = token, ["newPassword"] = Password });

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        await SignInAsync(server, email, owner: true);
    }

    [FunctionalFact]
    public async Task GivenTheOwnersFlag_WhenSigningInWithGoogle_ThenItIsABadRequest()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, body) = await PostAsync(server, "/api/auth/google", null, new Dictionary<string, object?>
        {
            ["idToken"] = Heimdall.GoogleIdToken("google-owner", NewEmail("owner"), nonce: "n"),
            ["nonce"] = "n",
            ["owner"] = true,
            ["device"] = Device()
        });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal([IdentityMessages.OwnerSignsInWithPassword],
            body.GetProperty("errors").EnumerateArray().Select(error => error.GetString()));
        Assert.Equal(0, Heimdall.RequestsTo("/api/auth/google"));
    }
}
