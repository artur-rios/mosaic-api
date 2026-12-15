using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Pairings;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Moving;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.Shared.Sync;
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
///     UC-11, end to end on the server: an unlocked full device opens a pairing, a new device without a session requests
///     it with the typed code or the QR code's secret, the full device reads the request and approves it with the keys
///     sealed to the new device, and the new device claims them with its device session (FR-AC-09); as a full device with
///     the vault key, or as an agent device with its projects' content keys (FR-DV-05). Every alternative flow the server
///     decides: expiry (AF-01), a wrong code or secret that reveals nothing (AF-02), a decline (AF-03), a second request
///     (AF-04), an agent device without projects (AF-07); only the account's full device that opened it reads or answers
///     it; the anonymous endpoints are rate limited; nothing secret is logged.
/// </summary>
/// <remarks>The sealed keys are random bytes: the server cannot tell them from sealed boxes, and never opens one.</remarks>
public class PairingsControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string PairingsRoute = "/api/pairings";
    private const string RequestRoute = "/api/pairings/request";
    private const string ClaimRoute = "/api/pairings/claim";

    private readonly RecordingLoggerProvider _logs = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly RecordingLiveConnections _live = new();
    private readonly List<string> _secrets = [];

    private WebApiHost<Program> Start() => StartServer(options =>
    {
        options.LoggerProviders.Add(_logs);
        options.TimeProvider = _clock;
        options.ConfigureServices = services =>
        {
            services.RemoveAll<ILiveConnections>();
            services.AddSingleton<ILiveConnections>(_live);
        };
    });

    private static string RandomBytes(int length)
    {
        var bytes = new byte[length];
        Random.Shared.NextBytes(bytes);

        return Convert.ToBase64String(bytes);
    }

    private static Dictionary<string, object?> NewDevice(string client = "App", string name = "Second laptop") => new()
    {
        ["name"] = name,
        ["platform"] = "Linux",
        ["client"] = client,
        ["encryptionPublicKey"] = RandomBytes(32),
        ["signingPublicKey"] = RandomBytes(32)
    };

    private string Remember(string secret)
    {
        _secrets.Add(secret);

        return secret;
    }

    /// <summary>A vault with its personal key and <paramref name="projects" /> project keys, created by the device.</summary>
    private static async Task<(Guid Personal, List<Guid> Projects)> CreateVaultAsync(WebApiHost<Program> server,
        string accessToken, int projects = 0)
    {
        var personal = Guid.NewGuid();
        var projectIds = Enumerable.Range(0, projects).Select(_ => Guid.NewGuid()).ToList();
        object Envelope() => new { wrappedKey = RandomBytes(73), salt = RandomBytes(16), opsLimit = 3, memLimit = 65536L };
        var body = new
        {
            passphraseEnvelope = Envelope(),
            recoveryEnvelope = Envelope(),
            contentKeys = projectIds.Select(id => new { id, kind = "Project", wrappedKey = RandomBytes(73) })
                .Prepend(new { id = personal, kind = "Personal", wrappedKey = RandomBytes(73) })
                .ToList()
        };

        var (status, _) = await SendAsync(server, HttpMethod.Post, "/api/vault", accessToken, body);
        Assert.Equal(HttpStatusCode.Created, status);

        return (personal, projectIds);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(WebApiHost<Program> server,
        HttpMethod method, string route, string? accessToken, object? body = null)
    {
        using var request = new HttpRequestMessage(method, route);

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        var response = await server.Client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);

        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private static List<string?> Errors(JsonElement body) =>
        [.. body.GetProperty("errors").EnumerateArray().Select(error => error.GetString())];

    private static JsonElement Data(JsonElement body) => body.GetProperty("data");

    /// <summary>An opened pairing, as its device shows it.</summary>
    private sealed record Opened(Guid PairingId, string Secret, string Code, JsonElement Data);

    private async Task<Opened> OpenAsync(WebApiHost<Program> server, string accessToken, string deviceKind = "Full",
        IEnumerable<Guid>? contentKeyIds = null)
    {
        var (status, body) = await SendAsync(server, HttpMethod.Post, PairingsRoute, accessToken,
            new { deviceKind, contentKeyIds = contentKeyIds?.Select(id => id.ToString()).ToList() });
        Assert.Equal(HttpStatusCode.Created, status);
        var data = Data(body);

        return new Opened(data.GetProperty("pairingId").GetGuid(), Remember(data.GetProperty("secret").GetString()!),
            Remember(data.GetProperty("code").GetString()!), data);
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> RequestAsync(WebApiHost<Program> server, object body) =>
        SendAsync(server, HttpMethod.Put, RequestRoute, null, body);

    /// <summary>Requests <paramref name="opened" /> with its code, as the person types it, and answers the claim token.</summary>
    private async Task<string> RequestByCodeAsync(WebApiHost<Program> server, Opened opened,
        Dictionary<string, object?>? device = null)
    {
        var typed = $"{opened.Code[..4].ToLowerInvariant()}-{opened.Code[4..]}";
        var (status, body) = await RequestAsync(server, new { code = typed, device = device ?? NewDevice() });
        Assert.Equal(HttpStatusCode.OK, status);

        return Remember(Data(body).GetProperty("claimToken").GetString()!);
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> ApproveAsync(WebApiHost<Program> server,
        string accessToken, Guid pairingId, object body) =>
        SendAsync(server, HttpMethod.Put, $"{PairingsRoute}/{pairingId}/approval", accessToken, body);

    private Task<(HttpStatusCode Status, JsonElement Body)> ClaimAsync(WebApiHost<Program> server, Guid pairingId,
        string claimToken) =>
        SendAsync(server, HttpMethod.Post, ClaimRoute, null, new { pairingId, claimToken });

    private string SealedKey()
    {
        return Remember(RandomBytes(32 + 48 + 29));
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

    private void NothingSecretWasLogged()
    {
        Assert.All(_logs.Entries, entry => Assert.All(_secrets, secret =>
            Assert.False(entry.ToString().Contains(secret, StringComparison.Ordinal),
                "A log entry holds a pairing's secret, code, token or sealed key.")));
    }

    [FunctionalFact]
    public async Task GivenAFullDeviceOfAVault_WhenItOpensAPairing_ThenItGetsASecretAndAnEightCharacterCodeTheServerKeepsOnlyHashesOf()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, creator.Access.Token);

        // Act
        var opened = await OpenAsync(server, creator.Access.Token);
        var stored = await QueryDatabaseAsync(server, database => database.Pairings.AsNoTracking()
            .Include(x => x.Keys).SingleAsync(x => x.PublicId == opened.PairingId, Token));

        // Assert
        Assert.Equal(PairingCodes.Normalize(opened.Code), opened.Code);
        Assert.Equal(43, opened.Secret.Length);
        Assert.Equal("Full", opened.Data.GetProperty("deviceKind").GetString());
        Assert.Equal(_clock.GetUtcNow().AddSeconds(600), opened.Data.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(PairingStatus.Open, stored.Status);
        Assert.Equal(PairingCodes.HashOf(opened.Code), stored.CodeHash);
        Assert.Equal(PairingTokens.HashOf(opened.Secret), stored.SecretHash);
        Assert.Equal(DeviceKeyGrantKind.VaultKey, Assert.Single(stored.Keys).Kind);
        NothingSecretWasLogged();
    }

    [FunctionalFact]
    public async Task GivenAConfiguredLifetime_WhenAPairingOpens_ThenItExpiresThatLongAfter()
    {
        // Arrange
        Env.Set(Shared.Pairings.PairingSettings.LifetimeVariable, "120");
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, creator.Access.Token);

        // Act
        var opened = await OpenAsync(server, creator.Access.Token);

        // Assert
        Assert.Equal(_clock.GetUtcNow().AddSeconds(120), opened.Data.GetProperty("expiresAt").GetDateTimeOffset());
    }

    [FunctionalFact]
    public async Task GivenAPairingForAFullDevice_WhenTheNewDeviceTypesTheCodeIsApprovedAndClaims_ThenItIsAFullDeviceWithTheSealedVaultKeyAndASession()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        var (personal, _) = await CreateVaultAsync(server, creator.Access.Token);
        var opened = await OpenAsync(server, creator.Access.Token);
        var device = NewDevice("App", "Work laptop");

        // Act: the new device asks, the User reads and approves it, and the new device claims.
        var claimToken = await RequestByCodeAsync(server, opened, device);
        var waiting = await ClaimAsync(server, opened.PairingId, claimToken);
        var (readStatus, read) = await SendAsync(server, HttpMethod.Get, $"{PairingsRoute}/{opened.PairingId}",
            creator.Access.Token);
        var sealedKey = SealedKey();
        var (approvedStatus, approved) = await ApproveAsync(server, creator.Access.Token, opened.PairingId,
            new { approved = true, sealedKeys = new[] { new { contentKeyId = (string?)null, sealedKey } } });
        var (claimStatus, claim) = await ClaimAsync(server, opened.PairingId, claimToken);
        var session = Data(claim);
        var accessToken = Remember(session.GetProperty("accessToken").GetString()!);
        Remember(session.GetProperty("renewalToken").GetString()!);
        var (keysStatus, keys) = await SendAsync(server, HttpMethod.Get, "/api/keys", accessToken);
        var again = await ClaimAsync(server, opened.PairingId, claimToken);

        // Assert
        Assert.Equal(HttpStatusCode.Accepted, waiting.Status);
        Assert.Equal("Requested", Data(waiting.Body).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, readStatus);
        Assert.Equal("Requested", Data(read).GetProperty("status").GetString());
        var requester = Data(read).GetProperty("requester");
        Assert.Equal("Work laptop", requester.GetProperty("name").GetString());
        Assert.Equal("App", requester.GetProperty("client").GetString());
        Assert.Equal((string)device["encryptionPublicKey"]!, requester.GetProperty("encryptionPublicKey").GetString());
        Assert.Equal(HttpStatusCode.OK, approvedStatus);
        Assert.Equal("Approved", Data(approved).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, claimStatus);
        Assert.Equal(creator.AccountId, session.GetProperty("accountId").GetGuid());
        Assert.Equal("Full", session.GetProperty("deviceKind").GetString());
        var claimed = Assert.Single(session.GetProperty("sealedKeys").EnumerateArray());
        Assert.Equal("VaultKey", claimed.GetProperty("kind").GetString());
        Assert.Equal(sealedKey, claimed.GetProperty("sealedKey").GetString());
        Assert.Equal(HttpStatusCode.OK, keysStatus);
        Assert.Equal(personal, Assert.Single(Data(keys).GetProperty("contentKeys").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(sealedKey,
            Assert.Single(Data(keys).GetProperty("sealedKeys").EnumerateArray()).GetProperty("sealedKey").GetString());
        Assert.Equal(HttpStatusCode.NotFound, again.Status);
        var stored = await QueryDatabaseAsync(server, database => database.Devices.AsNoTracking()
            .Include(x => x.KeyGrants).SingleAsync(x => x.PublicId == session.GetProperty("deviceId").GetGuid(), Token));
        Assert.Equal(DeviceKind.Full, stored.Kind);
        Assert.Equal("Work laptop", stored.Name);
        Assert.Equal(Convert.FromBase64String((string)device["encryptionPublicKey"]!), stored.EncryptionPublicKey);
        Assert.Equal(DeviceKeyGrantKind.VaultKey, Assert.Single(stored.KeyGrants).Kind);
        var pairing = await QueryDatabaseAsync(server, database => database.Pairings.AsNoTracking()
            .Include(x => x.Keys).SingleAsync(x => x.PublicId == opened.PairingId, Token));
        Assert.Equal(PairingStatus.Claimed, pairing.Status);
        Assert.All(pairing.Keys, key => Assert.Null(key.SealedKey));
        Assert.Equal([(creator.DeviceId, opened.PairingId)], _live.Requested);
        NothingSecretWasLogged();
    }

    [FunctionalFact]
    public async Task GivenAPairingForAnAgentDevice_WhenTheCliRequestsItWithTheQrSecretAndClaims_ThenItIsAnAgentWithItsProjectsKeysOnly()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        var (_, projects) = await CreateVaultAsync(server, creator.Access.Token, projects: 3);
        var chosen = projects.Take(2).Order().ToList();
        var opened = await OpenAsync(server, creator.Access.Token, "Agent", chosen);

        // Act
        var (requestStatus, request) = await RequestAsync(server,
            new { pairingId = opened.PairingId, secret = opened.Secret, device = NewDevice("Cli", "Build box") });
        var claimToken = Remember(Data(request).GetProperty("claimToken").GetString()!);
        var sealedKeys = chosen.Select(id => new { contentKeyId = (string?)id.ToString(), sealedKey = SealedKey() })
            .ToList();
        var (approvedStatus, _) = await ApproveAsync(server, creator.Access.Token, opened.PairingId,
            new { approved = true, sealedKeys });
        var (claimStatus, claim) = await ClaimAsync(server, opened.PairingId, claimToken);
        var accessToken = Remember(Data(claim).GetProperty("accessToken").GetString()!);
        var (_, keys) = await SendAsync(server, HttpMethod.Get, "/api/keys", accessToken);
        var vault = await SendAsync(server, HttpMethod.Get, "/api/vault", accessToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, requestStatus);
        Assert.Equal("Agent", Data(request).GetProperty("deviceKind").GetString());
        Assert.Equal(chosen, opened.Data.GetProperty("contentKeyIds").EnumerateArray().Select(id => id.GetGuid()));
        Assert.Equal(HttpStatusCode.OK, approvedStatus);
        Assert.Equal(HttpStatusCode.OK, claimStatus);
        Assert.Equal("Agent", Data(claim).GetProperty("deviceKind").GetString());
        Assert.Empty(Data(keys).GetProperty("contentKeys").EnumerateArray());
        var granted = Data(keys).GetProperty("sealedKeys").EnumerateArray().ToList();
        Assert.Equal(chosen, granted.Select(key => key.GetProperty("contentKeyId").GetGuid()));
        Assert.All(granted, key =>
        {
            Assert.Equal("ContentKey", key.GetProperty("kind").GetString());
            Assert.Equal("Project", key.GetProperty("contentKeyKind").GetString());
        });
        Assert.Equal(sealedKeys.Select(key => key.sealedKey), granted.Select(key => key.GetProperty("sealedKey").GetString()));
        Assert.Equal(HttpStatusCode.Forbidden, vault.Status);
        var device = await QueryDatabaseAsync(server, database => database.Devices.AsNoTracking()
            .Include(x => x.KeyGrants).ThenInclude(x => x.ContentKey)
            .SingleAsync(x => x.PublicId == Data(claim).GetProperty("deviceId").GetGuid(), Token));
        Assert.Equal(DeviceKind.Agent, device.Kind);
        Assert.Equal(DeviceClient.Cli, device.Client);
        Assert.Equal(chosen, device.KeyGrants.Select(grant => grant.ContentKey!.PublicId).Order());
        NothingSecretWasLogged();
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevicesPairing_WhenOpenedWithoutProjectsWithThePersonalKeyOrAnotherVaultsKey_ThenItIsRefused()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        var (personal, projects) = await CreateVaultAsync(server, creator.Access.Token, projects: 1);
        var other = await SignInDeviceAsync(server);
        var (_, othersProjects) = await CreateVaultAsync(server, other.Access.Token, projects: 1);

        // Act
        var none = await SendAsync(server, HttpMethod.Post, PairingsRoute, creator.Access.Token,
            new { deviceKind = "Agent", contentKeyIds = Array.Empty<string>() });
        var withPersonal = await SendAsync(server, HttpMethod.Post, PairingsRoute, creator.Access.Token,
            new { deviceKind = "Agent", contentKeyIds = new[] { personal.ToString() } });
        var withOthers = await SendAsync(server, HttpMethod.Post, PairingsRoute, creator.Access.Token,
            new { deviceKind = "Agent", contentKeyIds = new[] { othersProjects[0].ToString() } });
        var fullWithProjects = await SendAsync(server, HttpMethod.Post, PairingsRoute, creator.Access.Token,
            new { deviceKind = "Full", contentKeyIds = new[] { projects[0].ToString() } });
        var noKind = await SendAsync(server, HttpMethod.Post, PairingsRoute, creator.Access.Token, new { });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, none.Status);
        Assert.Equal([PairingMessages.ProjectsRequired], Errors(none.Body));
        Assert.Equal(HttpStatusCode.BadRequest, withPersonal.Status);
        Assert.Equal([PairingMessages.ProjectUnknown], Errors(withPersonal.Body));
        Assert.Equal([PairingMessages.ProjectUnknown], Errors(withOthers.Body));
        Assert.Equal([PairingMessages.FullDeviceTakesNoProjects], Errors(fullWithProjects.Body));
        Assert.Equal([PairingMessages.DeviceKindInvalid], Errors(noKind.Body));
        Assert.Equal(0, await QueryDatabaseAsync(server, database =>
            database.Pairings.CountAsync(x => x.Account.PublicId == creator.AccountId, Token)));
    }

    [FunctionalFact]
    public async Task GivenAnAgentDeviceOrAnAccountWithoutAVault_WhenItOpensAPairing_ThenItIsRefused()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, creator.Access.Token);
        var agent = await SignInDeviceAsync(server, (await QueryDatabaseAsync(server, database =>
            database.Accounts.SingleAsync(x => x.PublicId == creator.AccountId, Token))).HeimdallIdentityId);
        var agentToken = await AgentTokenAsync(server, agent);
        var withoutVault = await SignInDeviceAsync(server);

        // Act
        var byAgent = await SendAsync(server, HttpMethod.Post, PairingsRoute, agentToken, new { deviceKind = "Full" });
        var noVault = await SendAsync(server, HttpMethod.Post, PairingsRoute, withoutVault.Access.Token,
            new { deviceKind = "Full" });
        var anonymous = await SendAsync(server, HttpMethod.Post, PairingsRoute, null, new { deviceKind = "Full" });

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, byAgent.Status);
        Assert.Equal([PairingMessages.AgentDeviceCannotPair], Errors(byAgent.Body));
        Assert.Equal(HttpStatusCode.NotFound, noVault.Status);
        Assert.Equal([VaultMessages.VaultNotFound], Errors(noVault.Body));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.Status);
    }

    [FunctionalFact]
    public async Task GivenAPairing_WhenAnyDeviceButTheOneThatOpenedItReadsOrAnswersIt_ThenItDoesNotExistForIt()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var creator = await SignInDeviceAsync(server, identity);
        await CreateVaultAsync(server, creator.Access.Token);
        var sibling = await SignInDeviceAsync(server, identity);
        var stranger = await SignInDeviceAsync(server);
        var siblingAgent = await AgentTokenAsync(server, await SignInDeviceAsync(server, identity));
        var opened = await OpenAsync(server, creator.Access.Token);
        await RequestByCodeAsync(server, opened);
        var approval = new { approved = true, sealedKeys = new[] { new { contentKeyId = (string?)null, sealedKey = SealedKey() } } };

        // Act
        var siblingRead = await SendAsync(server, HttpMethod.Get, $"{PairingsRoute}/{opened.PairingId}", sibling.Access.Token);
        var strangerRead = await SendAsync(server, HttpMethod.Get, $"{PairingsRoute}/{opened.PairingId}",
            stranger.Access.Token);
        var agentRead = await SendAsync(server, HttpMethod.Get, $"{PairingsRoute}/{opened.PairingId}", siblingAgent);
        var siblingApproval = await ApproveAsync(server, sibling.Access.Token, opened.PairingId, approval);
        var strangerDecline = await ApproveAsync(server, stranger.Access.Token, opened.PairingId, new { approved = false });
        var agentApproval = await ApproveAsync(server, siblingAgent, opened.PairingId, approval);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, siblingRead.Status);
        Assert.Equal(HttpStatusCode.NotFound, strangerRead.Status);
        Assert.Equal(HttpStatusCode.Forbidden, agentRead.Status);
        Assert.Equal(HttpStatusCode.NotFound, siblingApproval.Status);
        Assert.Equal(HttpStatusCode.NotFound, strangerDecline.Status);
        Assert.Equal(HttpStatusCode.Forbidden, agentApproval.Status);
        var stored = await QueryDatabaseAsync(server, database =>
            database.Pairings.AsNoTracking().SingleAsync(x => x.PublicId == opened.PairingId, Token));
        Assert.Equal(PairingStatus.Requested, stored.Status);
    }

    [FunctionalFact]
    public async Task GivenAWrongCodeOrSecret_WhenANewDeviceRequestsAPairing_ThenItIsRefusedWithTheSameAnswerAsAnUnknownPairing()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, creator.Access.Token);
        var opened = await OpenAsync(server, creator.Access.Token);
        var wrongCode = opened.Code[0] == '2' ? "3" + opened.Code[1..] : "2" + opened.Code[1..];

        // Act
        var byCode = await RequestAsync(server, new { code = wrongCode, device = NewDevice() });
        var bySecret = await RequestAsync(server,
            new { pairingId = opened.PairingId, secret = PairingTokens.New(), device = NewDevice() });
        var byUnknownPairing = await RequestAsync(server,
            new { pairingId = Guid.NewGuid(), secret = opened.Secret, device = NewDevice() });
        var malformed = await RequestAsync(server, new { code = "0OIL-1234", device = NewDevice() });
        var nothing = await RequestAsync(server, new { device = NewDevice() });
        var claim = await ClaimAsync(server, opened.PairingId, PairingTokens.New());

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, byCode.Status);
        Assert.Equal([PairingMessages.PairingNotFound], Errors(byCode.Body));
        Assert.Equal(Errors(byCode.Body), Errors(bySecret.Body));
        Assert.Equal(Errors(byCode.Body), Errors(byUnknownPairing.Body));
        Assert.Equal(JsonValueKind.Null, bySecret.Body.GetProperty("data").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, bySecret.Status);
        Assert.Equal(HttpStatusCode.NotFound, byUnknownPairing.Status);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.Status);
        Assert.Equal([PairingMessages.PairingCodeInvalid], Errors(malformed.Body));
        Assert.Equal([PairingMessages.PairingSecretRequired], Errors(nothing.Body));
        Assert.Equal(HttpStatusCode.NotFound, claim.Status);
        var stored = await QueryDatabaseAsync(server, database =>
            database.Pairings.AsNoTracking().SingleAsync(x => x.PublicId == opened.PairingId, Token));
        Assert.Equal(PairingStatus.Open, stored.Status);
        NothingSecretWasLogged();
    }

    [FunctionalFact]
    public async Task GivenARequestedPairing_WhenASecondDeviceRequestsIt_ThenItIsRefusedAndTheFirstDeviceKeepsIt()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, creator.Access.Token);
        var opened = await OpenAsync(server, creator.Access.Token);
        var first = NewDevice(name: "First");
        await RequestByCodeAsync(server, opened, first);

        // Act
        var byCode = await RequestAsync(server, new { code = opened.Code, device = NewDevice(name: "Second") });
        var bySecret = await RequestAsync(server,
            new { pairingId = opened.PairingId, secret = opened.Secret, device = NewDevice(name: "Third") });
        var (_, read) = await SendAsync(server, HttpMethod.Get, $"{PairingsRoute}/{opened.PairingId}",
            creator.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, byCode.Status);
        Assert.Equal([PairingMessages.PairingAlreadyRequested], Errors(byCode.Body));
        Assert.Equal(HttpStatusCode.Conflict, bySecret.Status);
        Assert.Equal("First", Data(read).GetProperty("requester").GetProperty("name").GetString());
        Assert.Single(_live.Requested);
    }

    [FunctionalFact]
    public async Task GivenTwoDevicesRequestingOnePairingAtOnce_WhenBothAreAnswered_ThenExactlyOneIsAccepted()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, creator.Access.Token);
        var opened = await OpenAsync(server, creator.Access.Token);

        // Act
        var answers = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => RequestAsync(server, new { code = opened.Code, device = NewDevice() })));

        // Assert
        Assert.Single(answers, answer => answer.Status == HttpStatusCode.OK);
        Assert.All(answers.Where(answer => answer.Status != HttpStatusCode.OK),
            answer => Assert.Equal(HttpStatusCode.Conflict, answer.Status));
    }

    [FunctionalFact]
    public async Task GivenARequestedPairing_WhenTheUserDeclines_ThenTheNewDeviceIsToldItWasDeclinedAndNoDeviceCanUseIt()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, creator.Access.Token);
        var opened = await OpenAsync(server, creator.Access.Token);
        var claimToken = await RequestByCodeAsync(server, opened);

        // Act
        var (declineStatus, declined) = await ApproveAsync(server, creator.Access.Token, opened.PairingId,
            new { approved = false });
        var claim = await ClaimAsync(server, opened.PairingId, claimToken);
        var request = await RequestAsync(server,
            new { pairingId = opened.PairingId, secret = opened.Secret, device = NewDevice() });
        var byCode = await RequestAsync(server, new { code = opened.Code, device = NewDevice() });
        var approveAfter = await ApproveAsync(server, creator.Access.Token, opened.PairingId,
            new { approved = true, sealedKeys = new[] { new { contentKeyId = (string?)null, sealedKey = SealedKey() } } });

        // Assert
        Assert.Equal(HttpStatusCode.OK, declineStatus);
        Assert.Equal("Declined", Data(declined).GetProperty("status").GetString());
        Assert.Equal((HttpStatusCode)410, claim.Status);
        Assert.Equal([PairingMessages.PairingDeclined], Errors(claim.Body));
        Assert.Equal((HttpStatusCode)410, request.Status);
        Assert.Equal(HttpStatusCode.NotFound, byCode.Status);
        Assert.Equal(HttpStatusCode.Conflict, approveAfter.Status);
        Assert.Equal([PairingMessages.PairingFinished], Errors(approveAfter.Body));
        Assert.Equal(1, await QueryDatabaseAsync(server, database =>
            database.Devices.CountAsync(x => x.Account.PublicId == creator.AccountId, Token)));
    }

    [FunctionalFact]
    public async Task GivenAnOpenPairing_WhenTheUserClosesItBeforeAnyDeviceAsks_ThenItsCodeNoLongerWorks()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, creator.Access.Token);
        var opened = await OpenAsync(server, creator.Access.Token);

        // Act
        var (closeStatus, _) = await ApproveAsync(server, creator.Access.Token, opened.PairingId, new { approved = false });
        var bySecret = await RequestAsync(server,
            new { pairingId = opened.PairingId, secret = opened.Secret, device = NewDevice() });
        var byCode = await RequestAsync(server, new { code = opened.Code, device = NewDevice() });

        // Assert
        Assert.Equal(HttpStatusCode.OK, closeStatus);
        Assert.Equal((HttpStatusCode)410, bySecret.Status);
        Assert.Equal([PairingMessages.PairingExpired], Errors(bySecret.Body));
        Assert.Equal(HttpStatusCode.NotFound, byCode.Status);
    }

    [FunctionalFact]
    public async Task GivenAPairingPastItsLifetime_WhenItIsRequestedReadApprovedOrClaimed_ThenEachIsToldItExpired()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, creator.Access.Token);
        var unrequested = await OpenAsync(server, creator.Access.Token);
        var requested = await OpenAsync(server, creator.Access.Token);
        var approved = await OpenAsync(server, creator.Access.Token);
        await RequestByCodeAsync(server, requested);
        var claimToken = await RequestByCodeAsync(server, approved);
        await ApproveAsync(server, creator.Access.Token, approved.PairingId,
            new { approved = true, sealedKeys = new[] { new { contentKeyId = (string?)null, sealedKey = SealedKey() } } });
        _clock.Advance(TimeSpan.FromSeconds(600));

        // Act
        var request = await RequestAsync(server, new { code = unrequested.Code, device = NewDevice() });
        var (_, read) = await SendAsync(server, HttpMethod.Get, $"{PairingsRoute}/{requested.PairingId}",
            creator.Access.Token);
        var approval = await ApproveAsync(server, creator.Access.Token, requested.PairingId,
            new { approved = true, sealedKeys = new[] { new { contentKeyId = (string?)null, sealedKey = SealedKey() } } });
        var claim = await ClaimAsync(server, approved.PairingId, claimToken);

        // Assert
        Assert.Equal((HttpStatusCode)410, request.Status);
        Assert.Equal([PairingMessages.PairingExpired], Errors(request.Body));
        Assert.Equal("Expired", Data(read).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, approval.Status);
        Assert.Equal((HttpStatusCode)410, claim.Status);
        Assert.Equal([PairingMessages.PairingExpired], Errors(claim.Body));
        Assert.Equal(1, await QueryDatabaseAsync(server, database =>
            database.Devices.CountAsync(x => x.Account.PublicId == creator.AccountId, Token)));
    }

    [FunctionalFact]
    public async Task GivenFinishedPairings_WhenTheAccountOpensAnother_ThenTheyAreRemovedAndOnlyTheNewOneRemains()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, creator.Access.Token);
        var declined = await OpenAsync(server, creator.Access.Token);
        await ApproveAsync(server, creator.Access.Token, declined.PairingId, new { approved = false });
        await OpenAsync(server, creator.Access.Token);
        _clock.Advance(TimeSpan.FromSeconds(600));

        // Act
        var latest = await OpenAsync(server, creator.Access.Token);

        // Assert
        var remaining = await QueryDatabaseAsync(server, database => database.Pairings.AsNoTracking()
            .Where(x => x.Account.PublicId == creator.AccountId).Select(x => x.PublicId).ToListAsync(Token));
        Assert.Equal([latest.PairingId], remaining);
    }

    [FunctionalFact]
    public async Task GivenWrongSealedKeysOrAnUnrequestedPairing_WhenTheUserApproves_ThenItIsRefusedAndNothingIsStored()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        var (_, projects) = await CreateVaultAsync(server, creator.Access.Token, projects: 2);
        var unrequested = await OpenAsync(server, creator.Access.Token);
        var agent = await OpenAsync(server, creator.Access.Token, "Agent", projects);
        await RequestAsync(server, new { code = agent.Code, device = NewDevice("Cli") });

        // Act
        var early = await ApproveAsync(server, creator.Access.Token, unrequested.PairingId,
            new { approved = true, sealedKeys = new[] { new { contentKeyId = (string?)null, sealedKey = SealedKey() } } });
        var missing = await ApproveAsync(server, creator.Access.Token, agent.PairingId,
            new { approved = true, sealedKeys = new[] { new { contentKeyId = (string?)projects[0].ToString(), sealedKey = SealedKey() } } });
        var tooShort = await ApproveAsync(server, creator.Access.Token, agent.PairingId,
            new
            {
                approved = true,
                sealedKeys = projects.Select(id => new { contentKeyId = id.ToString(), sealedKey = RandomBytes(32) })
            });
        var noAnswer = await ApproveAsync(server, creator.Access.Token, agent.PairingId, new { });

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, early.Status);
        Assert.Equal([PairingMessages.PairingNotRequested], Errors(early.Body));
        Assert.Equal(HttpStatusCode.BadRequest, missing.Status);
        Assert.Equal([PairingMessages.SealedKeysInvalid], Errors(missing.Body));
        Assert.Equal([PairingMessages.SealedKeysInvalid], Errors(tooShort.Body));
        Assert.Equal([PairingMessages.ApprovalRequired], Errors(noAnswer.Body));
        var stored = await QueryDatabaseAsync(server, database => database.Pairings.AsNoTracking()
            .Include(x => x.Keys).SingleAsync(x => x.PublicId == agent.PairingId, Token));
        Assert.Equal(PairingStatus.Requested, stored.Status);
        Assert.All(stored.Keys, key => Assert.Null(key.SealedKey));
    }

    [FunctionalFact]
    public async Task GivenAnAgentPairing_WhenTheAppRequestsIt_ThenItIsToldOnlyTheCliJoinsAsAnAgent()
    {
        // Arrange
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        var (_, projects) = await CreateVaultAsync(server, creator.Access.Token, projects: 1);
        var opened = await OpenAsync(server, creator.Access.Token, "Agent", projects);

        // Act
        var request = await RequestAsync(server, new { code = opened.Code, device = NewDevice("App") });
        var badDevice = await RequestAsync(server,
            new { code = opened.Code, device = new { platform = "Linux", client = "Cli", encryptionPublicKey = RandomBytes(8) } });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, request.Status);
        Assert.Equal([PairingMessages.AgentDeviceMustBeCli], Errors(request.Body));
        Assert.Equal(HttpStatusCode.BadRequest, badDevice.Status);
        Assert.Contains(IdentityMessages.EncryptionKeyInvalid, Errors(badDevice.Body));
    }

    [FunctionalFact]
    public async Task GivenOneAddressThatSpentTheAnonymousBudget_WhenItRequestsAPairingAgain_ThenItIs429WithRetryAfter()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_ADDRESS_PERMIT_LIMIT", "2");
        Env.Set("MOSAIC_RATE_LIMIT_ADDRESS_WINDOW_SECONDS", "60");
        var server = Start();
        await RequestAsync(server, new { code = "2222-2222", device = NewDevice() });
        await RequestAsync(server, new { code = "3333-3333", device = NewDevice() });

        // Act
        var response = await server.Client.PutAsJsonAsync(RequestRoute,
            new { code = "4444-4444", device = NewDevice() }, Token);

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(60), response.Headers.RetryAfter!.Delta);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)).RootElement;
        Assert.Equal([RateLimitingConfiguration.TooManyRequests], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenAPairingThatSpentItsClaimBudget_WhenClaimedAgain_ThenItIs429AndClaimsOnceTheWindowEnds()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_CLAIM_PERMIT_LIMIT", "2");
        Env.Set("MOSAIC_RATE_LIMIT_CLAIM_WINDOW_SECONDS", "60");
        var server = Start();
        var creator = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, creator.Access.Token);
        var opened = await OpenAsync(server, creator.Access.Token);
        var claimToken = await RequestByCodeAsync(server, opened);
        await ClaimAsync(server, opened.PairingId, claimToken);
        await ClaimAsync(server, opened.PairingId, claimToken);

        // Act
        var refused = await ClaimAsync(server, opened.PairingId, claimToken);
        _clock.Advance(TimeSpan.FromSeconds(60));
        var later = await ClaimAsync(server, opened.PairingId, claimToken);

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
        Assert.Equal([IdentityMessages.TooManyAttempts], Errors(refused.Body));
        Assert.Equal(HttpStatusCode.Accepted, later.Status);
    }

    [FunctionalFact]
    public async Task GivenOneAddressThatSpentThePairingClaimBudget_WhenItClaimsAgain_ThenItIs429AndTheSignInBudgetIsUntouched()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_PAIRING_PERMIT_LIMIT", "2");
        Env.Set("MOSAIC_RATE_LIMIT_ADDRESS_PERMIT_LIMIT", "1");
        var server = Start();
        await ClaimAsync(server, Guid.NewGuid(), PairingTokens.New());
        await ClaimAsync(server, Guid.NewGuid(), PairingTokens.New());

        // Act
        var refused = await ClaimAsync(server, Guid.NewGuid(), PairingTokens.New());
        var request = await RequestAsync(server, new { code = "2222-2222", device = NewDevice() });

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
        Assert.Equal(HttpStatusCode.NotFound, request.Status);
    }

    /// <summary>Records what the server tells the devices instead of sending it through the hub.</summary>
    private sealed class RecordingLiveConnections : ILiveConnections
    {
        private readonly List<(Guid DeviceId, Guid PairingId)> _requested = [];

        public IReadOnlyList<(Guid DeviceId, Guid PairingId)> Requested
        {
            get
            {
                lock (_requested)
                {
                    return [.. _requested];
                }
            }
        }

        public Task CloseAccountAsync(Guid accountId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SignOutDeviceAsync(Guid accountId, Guid deviceId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task ItemsChangedAsync(Guid accountId, Guid uploaderId, ItemChange change,
            IReadOnlyCollection<Guid> agentDeviceIds, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task VaultMovedAsync(Guid accountId, VaultMoveOutput move, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task SubscriptionChangedAsync(Guid accountId, SubscriptionView subscription,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public Task KeysChangedAsync(Guid accountId, int vaultKeyVersion, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task PairingRequestedAsync(Guid deviceId, Guid pairingId, CancellationToken cancellationToken)
        {
            lock (_requested)
            {
                _requested.Add((deviceId, pairingId));
            }

            return Task.CompletedTask;
        }
    }
}
