using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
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

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-10, end to end on the server: another device of the account reads the envelopes (<c>GET /api/vault</c>) and the
///     content keys wrapped by the vault key (<c>GET /api/keys</c>) exactly as the vault's creation stored them, to open
///     them itself (FR-VK-07); an account without a vault has none (404); an account reaches only its own; an agent device
///     is refused the envelopes and receives no wrapped content key; nothing of them is logged or cached.
/// </summary>
public class VaultControllerUnlockTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string VaultRoute = "/api/vault";
    private const string KeysRoute = "/api/keys";

    private readonly RecordingLoggerProvider _logs = new();

    private WebApiHost<Program> Start() => StartServer(options => options.LoggerProviders.Add(_logs));

    /// <summary>Random bytes stand for what the device wraps: the server cannot tell them from ciphertext.</summary>
    private static string RandomBytes(int length)
    {
        var bytes = new byte[length];
        Random.Shared.NextBytes(bytes);

        return Convert.ToBase64String(bytes);
    }

    private static Dictionary<string, object?> Envelope(int opsLimit = 3, long memLimit = 268435456L) => new()
    {
        ["wrappedKey"] = RandomBytes(73),
        ["salt"] = RandomBytes(16),
        ["opsLimit"] = opsLimit,
        ["memLimit"] = memLimit
    };

    /// <summary>The personal content key, unless <paramref name="kind" /> says otherwise.</summary>
    private static Dictionary<string, object?> ContentKey(Guid? id = null, string kind = "Personal") => new()
    {
        ["id"] = (id ?? Guid.NewGuid()).ToString(),
        ["kind"] = kind,
        ["wrappedKey"] = RandomBytes(73)
    };

    private static Dictionary<string, object?> ProjectKey(Guid? id = null) => ContentKey(id, "Project");

    private static Dictionary<string, object?> NewVault(params Dictionary<string, object?>[] contentKeys) => new()
    {
        ["passphraseEnvelope"] = Envelope(4, 65536L),
        ["recoveryEnvelope"] = Envelope(),
        ["contentKeys"] = contentKeys.Length == 0 ? [ContentKey()] : contentKeys
    };

    private static async Task CreateAsync(WebApiHost<Program> server, string accessToken, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, VaultRoute);
        request.Content = JsonContent.Create(body);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var response = await server.Client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> GetAsync(
        WebApiHost<Program> server, string route, string? accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, route);

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        var response = await server.Client.SendAsync(request, Token);
        var answer = await response.Content.ReadAsStringAsync(Token);

        return (response.StatusCode, answer.Length == 0 ? default : JsonDocument.Parse(answer).RootElement, response);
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

    private static void SameEnvelope(Dictionary<string, object?> sent, JsonElement read)
    {
        Assert.Equal((string)sent["wrappedKey"]!, read.GetProperty("wrappedKey").GetString());
        Assert.Equal((string)sent["salt"]!, read.GetProperty("salt").GetString());
        Assert.Equal((int)sent["opsLimit"]!, read.GetProperty("opsLimit").GetInt32());
        Assert.Equal((long)sent["memLimit"]!, read.GetProperty("memLimit").GetInt64());
    }

    private void NothingWasLogged(Dictionary<string, object?> vault)
    {
        var secrets = new[] { "passphraseEnvelope", "recoveryEnvelope" }
            .SelectMany(name => new[]
            {
                (string)((Dictionary<string, object?>)vault[name]!)["wrappedKey"]!,
                (string)((Dictionary<string, object?>)vault[name]!)["salt"]!
            })
            .Concat(((IEnumerable<Dictionary<string, object?>>)vault["contentKeys"]!).Select(key => (string)key["wrappedKey"]!))
            .ToList();

        Assert.All(_logs.Entries, entry => Assert.All(secrets, secret =>
            Assert.False(entry.ToString().Contains(secret, StringComparison.Ordinal),
                "A log entry holds what the vault's reads answered.")));
    }

    [FunctionalFact]
    public async Task GivenAVaultCreatedOnOneDevice_WhenAnotherDeviceOfTheAccountReadsIt_ThenItGetsTheEnvelopesExactlyAsStored()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var creator = await SignInDeviceAsync(server, identity);
        var joining = await SignInDeviceAsync(server, identity);
        var vault = NewVault();
        await CreateAsync(server, creator.Access.Token, vault);

        // Act
        var (status, body, response) = await GetAsync(server, VaultRoute, joining.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(VaultMessages.VaultRead, body.GetProperty("messages")[0].GetString());
        var data = body.GetProperty("data");
        SameEnvelope((Dictionary<string, object?>)vault["passphraseEnvelope"]!, data.GetProperty("passphraseEnvelope"));
        SameEnvelope((Dictionary<string, object?>)vault["recoveryEnvelope"]!, data.GetProperty("recoveryEnvelope"));
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        NothingWasLogged(vault);
    }

    [FunctionalFact]
    public async Task GivenAVaultCreatedOnOneDevice_WhenAnotherDeviceReadsTheKeys_ThenItGetsEachWrappedContentKeySortedByIdentifier()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var creator = await SignInDeviceAsync(server, identity);
        var joining = await SignInDeviceAsync(server, identity);
        var personal = ContentKey(Guid.Parse("d4444444-0000-4000-8000-000000000000"));
        var project = ProjectKey(Guid.Parse("a1111111-0000-4000-8000-000000000000"));
        var vault = NewVault(personal, project);
        await CreateAsync(server, creator.Access.Token, vault);

        // Act
        var (status, body, response) = await GetAsync(server, KeysRoute, joining.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(VaultMessages.ContentKeysRead, body.GetProperty("messages")[0].GetString());
        var keys = body.GetProperty("data").GetProperty("contentKeys").EnumerateArray().ToList();
        Assert.Equal([(string)project["id"]!, (string)personal["id"]!], keys.Select(x => x.GetProperty("id").GetString()));
        Assert.Equal([(string)project["wrappedKey"]!, (string)personal["wrappedKey"]!],
            keys.Select(x => x.GetProperty("wrappedKey").GetString()));
        Assert.Equal(["Project", "Personal"], keys.Select(x => x.GetProperty("kind").GetString()));
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        NothingWasLogged(vault);
    }

    [FunctionalFact]
    public async Task GivenAnAccountWithoutAVault_WhenItsDeviceReadsTheVault_ThenItIsNotFoundAndHasNoKeys()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, body, _) = await GetAsync(server, VaultRoute, device.Access.Token);
        var (keysStatus, keysBody, _) = await GetAsync(server, KeysRoute, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal(VaultMessages.VaultNotFound, body.GetProperty("errors")[0].GetString());
        Assert.Equal(HttpStatusCode.OK, keysStatus);
        Assert.Empty(keysBody.GetProperty("data").GetProperty("contentKeys").EnumerateArray());
    }

    [FunctionalFact]
    public async Task GivenAnotherAccountsVault_WhenThisAccountsDeviceReads_ThenItReachesOnlyItsOwnVault()
    {
        // Arrange
        var server = Start();
        var other = await SignInDeviceAsync(server);
        var device = await SignInDeviceAsync(server);
        var otherVault = NewVault();
        await CreateAsync(server, other.Access.Token, otherVault);

        // Act
        var (before, _, _) = await GetAsync(server, VaultRoute, device.Access.Token);
        var (_, keysBefore, _) = await GetAsync(server, KeysRoute, device.Access.Token);
        var mine = NewVault();
        await CreateAsync(server, device.Access.Token, mine);
        var (after, body, _) = await GetAsync(server, VaultRoute, device.Access.Token);
        var (_, keysAfter, _) = await GetAsync(server, KeysRoute, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, before);
        Assert.Empty(keysBefore.GetProperty("data").GetProperty("contentKeys").EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, after);
        SameEnvelope((Dictionary<string, object?>)mine["passphraseEnvelope"]!,
            body.GetProperty("data").GetProperty("passphraseEnvelope"));
        var key = Assert.Single(keysAfter.GetProperty("data").GetProperty("contentKeys").EnumerateArray());
        Assert.Equal((string)((Dictionary<string, object?>[])mine["contentKeys"]!)[0]["wrappedKey"]!,
            key.GetProperty("wrappedKey").GetString());
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItReadsTheVault_ThenTheEnvelopesAreRefusedAndItReceivesNoWrappedContentKey()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var creator = await SignInDeviceAsync(server, identity);
        var vault = NewVault();
        await CreateAsync(server, creator.Access.Token, vault);
        var agentToken = await AgentTokenAsync(server, await SignInDeviceAsync(server, identity));

        // Act
        var (status, body, _) = await GetAsync(server, VaultRoute, agentToken);
        var (keysStatus, keysBody, _) = await GetAsync(server, KeysRoute, agentToken);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(VaultMessages.AgentDeviceCannotReadVault, body.GetProperty("errors")[0].GetString());
        Assert.False(body.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object);
        Assert.Equal(HttpStatusCode.OK, keysStatus);
        Assert.Empty(keysBody.GetProperty("data").GetProperty("contentKeys").EnumerateArray());
    }

    [FunctionalFact]
    public async Task GivenNoAccessToken_WhenTheVaultOrItsKeysAreRead_ThenItIsUnauthorized()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, _, _) = await GetAsync(server, VaultRoute, null);
        var (keysStatus, _, _) = await GetAsync(server, KeysRoute, null);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal(HttpStatusCode.Unauthorized, keysStatus);
    }
}
