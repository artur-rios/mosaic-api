using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Entities;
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
///     UC-28, end to end on the server: a full device stores a new project's content key, wrapped by the vault key, through
///     <c>PUT /api/keys/{id}</c> (FR-VK-15); the account's other full devices read it with <c>GET /api/keys</c>, and items
///     encrypted with it upload (FR-VK-16). The same key sent again changes nothing; another key under its identifier is a
///     conflict; only a project's key is made on its own; an agent device is refused (AF-04); an account without a vault
///     has none to add to; nothing of the key is logged or cached.
/// </summary>
public class KeysControllerCreateTests(FunctionalFixture fixture) : FunctionalTest(fixture)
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

    private static Dictionary<string, object?> Envelope() => new()
    {
        ["wrappedKey"] = RandomBytes(73),
        ["salt"] = RandomBytes(16),
        ["opsLimit"] = 3,
        ["memLimit"] = 268435456L
    };

    private static async Task CreateVaultAsync(WebApiHost<Program> server, string accessToken)
    {
        var vault = new Dictionary<string, object?>
        {
            ["passphraseEnvelope"] = Envelope(),
            ["recoveryEnvelope"] = Envelope(),
            ["contentKeys"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["id"] = Guid.NewGuid().ToString(), ["kind"] = "Personal", ["wrappedKey"] = RandomBytes(73)
                }
            }
        };
        var (status, _) = await SendAsync(server, HttpMethod.Post, VaultRoute, accessToken, vault);
        Assert.Equal(HttpStatusCode.Created, status);
    }

    private static Dictionary<string, object?> ProjectKey(string? wrappedKey = null, string kind = "Project") => new()
    {
        ["kind"] = kind,
        ["wrappedKey"] = wrappedKey ?? RandomBytes(73)
    };

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(WebApiHost<Program> server,
        HttpMethod method, string route, string? accessToken, object? body = null)
    {
        var (status, answer, _) = await SendWithResponseAsync(server, method, route, accessToken, body);

        return (status, answer);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)>
        SendWithResponseAsync(WebApiHost<Program> server, HttpMethod method, string route, string? accessToken,
            object? body = null)
    {
        using var request = new HttpRequestMessage(method, route);

        if (body is not null)
        {
            request.Content = body is string text
                ? new StringContent(text, Encoding.UTF8, "application/json")
                : JsonContent.Create(body);
        }

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        var response = await server.Client.SendAsync(request, Token);
        var answer = await response.Content.ReadAsStringAsync(Token);

        return (response.StatusCode, answer.Length == 0 ? default : JsonDocument.Parse(answer).RootElement, response);
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> PutKeyAsync(WebApiHost<Program> server,
        string? accessToken, Guid keyId, object? body) =>
        SendAsync(server, HttpMethod.Put, $"{KeysRoute}/{keyId}", accessToken, body);

    private static List<string?> Errors(JsonElement body) =>
        [.. body.GetProperty("errors").EnumerateArray().Select(error => error.GetString())];

    private static Task<List<ContentKey>> KeysOfAsync(WebApiHost<Program> server, Guid accountId) =>
        QueryDatabaseAsync(server, database => database.ContentKeys
            .Where(x => x.Account.PublicId == accountId).OrderBy(x => x.PublicId).ToListAsync(Token));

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

    private void NothingWasLogged(params string[] values) =>
        Assert.All(_logs.Entries, entry => Assert.All(values, value =>
            Assert.False(entry.ToString().Contains(value, StringComparison.Ordinal),
                "A log entry holds a wrapped key.")));

    [FunctionalFact]
    public async Task GivenAVault_WhenAFullDeviceStoresAProjectsKey_ThenTheOtherFullDevicesReadItAndItsItemsUpload()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var creator = await SignInDeviceAsync(server, identity);
        var other = await SignInDeviceAsync(server, identity);
        await CreateVaultAsync(server, creator.Access.Token);
        var keyId = Guid.NewGuid();
        var key = ProjectKey();

        // Act
        var (status, body, response) = await SendWithResponseAsync(server, HttpMethod.Put, $"{KeysRoute}/{keyId}",
            creator.Access.Token, key);

        // Assert
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(VaultMessages.ContentKeyCreated, body.GetProperty("messages")[0].GetString());
        Assert.True(body.GetProperty("data").GetProperty("created").GetBoolean());
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());

        var (_, read) = await SendAsync(server, HttpMethod.Get, KeysRoute, other.Access.Token);
        var listed = Assert.Single(read.GetProperty("data").GetProperty("contentKeys").EnumerateArray(),
            x => x.GetProperty("id").GetString() == keyId.ToString());
        Assert.Equal("Project", listed.GetProperty("kind").GetString());
        Assert.Equal((string)key["wrappedKey"]!, listed.GetProperty("wrappedKey").GetString());

        var upload = await ItemRequests.UploadAsync(server, creator.Access.Token, Guid.NewGuid(), [1, 2, 3], keyId);
        Assert.Equal(HttpStatusCode.OK, upload.Status);
        NothingWasLogged((string)key["wrappedKey"]!);
    }

    [FunctionalFact]
    public async Task GivenAStoredKey_WhenTheSameKeyIsSentAgain_ThenItAnswersStoredAndTheAccountHoldsOneCopy()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, device.Access.Token);
        var keyId = Guid.NewGuid();
        var key = ProjectKey();
        await PutKeyAsync(server, device.Access.Token, keyId, key);

        // Act
        var (status, body) = await PutKeyAsync(server, device.Access.Token, keyId, key);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body.GetProperty("data").GetProperty("created").GetBoolean());
        Assert.Single(await KeysOfAsync(server, device.AccountId), x => x.PublicId == keyId);
    }

    [FunctionalFact]
    public async Task GivenAStoredKey_WhenAnotherKeyIsSentUnderItsIdentifier_ThenItIsAConflictAndTheFirstStays()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, device.Access.Token);
        var keyId = Guid.NewGuid();
        var first = ProjectKey();
        await PutKeyAsync(server, device.Access.Token, keyId, first);

        // Act
        var (status, body) = await PutKeyAsync(server, device.Access.Token, keyId, ProjectKey());

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal([VaultMessages.ContentKeyTaken], Errors(body));
        var stored = Assert.Single(await KeysOfAsync(server, device.AccountId), x => x.PublicId == keyId);
        Assert.Equal(Convert.FromBase64String((string)first["wrappedKey"]!), stored.WrappedKey);
    }

    [FunctionalFact]
    public async Task GivenTwoTriesOfTheSameKeyAtOnce_WhenBothAreStored_ThenBothSucceedAndTheAccountHoldsOneCopy()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, device.Access.Token);
        var keyId = Guid.NewGuid();
        var key = ProjectKey();

        // Act
        var answers = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => PutKeyAsync(server, device.Access.Token, keyId, key)));

        // Assert
        Assert.All(answers, answer => Assert.True(answer.Status is HttpStatusCode.Created or HttpStatusCode.OK,
            answer.Status.ToString()));
        Assert.Single(answers, answer => answer.Status == HttpStatusCode.Created);
        Assert.Single(await KeysOfAsync(server, device.AccountId), x => x.PublicId == keyId);
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItStoresAKey_ThenItIsRefusedAndNothingIsStored()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var full = await SignInDeviceAsync(server, identity);
        var agent = await SignInDeviceAsync(server, identity);
        await CreateVaultAsync(server, full.Access.Token);
        var agentToken = await AgentTokenAsync(server, agent);
        var keyId = Guid.NewGuid();

        // Act
        var (status, body) = await PutKeyAsync(server, agentToken, keyId, ProjectKey());

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal([VaultMessages.AgentDeviceCannotCreateKey], Errors(body));
        Assert.DoesNotContain(await KeysOfAsync(server, full.AccountId), x => x.PublicId == keyId);
    }

    [FunctionalFact]
    public async Task GivenNoVault_WhenAKeyIsStored_ThenItIsNotFoundAndNothingIsStored()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, body) = await PutKeyAsync(server, device.Access.Token, Guid.NewGuid(), ProjectKey());

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal([VaultMessages.VaultNotFound], Errors(body));
        Assert.Empty(await KeysOfAsync(server, device.AccountId));
    }

    public static TheoryData<string, string, string, string> WrongKeys() => new()
    {
        { "the personal kind", Guid.NewGuid().ToString(), "{\"kind\":\"Personal\",\"wrappedKey\":\"AQID\"}", VaultMessages.ProjectKeyOnly },
        { "no kind", Guid.NewGuid().ToString(), "{\"wrappedKey\":\"AQID\"}", VaultMessages.ContentKeyInvalid },
        { "no wrapped key", Guid.NewGuid().ToString(), "{\"kind\":\"Project\"}", VaultMessages.ContentKeyInvalid },
        { "a wrapped key that is not base64", Guid.NewGuid().ToString(), "{\"kind\":\"Project\",\"wrappedKey\":\"not base64!\"}", VaultMessages.ContentKeyInvalid },
        { "an identifier that is no UUID", "project-key", "{\"kind\":\"Project\",\"wrappedKey\":\"AQID\"}", VaultMessages.ContentKeyInvalid }
    };

    [FunctionalTheory]
    [MemberData(nameof(WrongKeys))]
    public async Task GivenAKeyThatIsNotOneMosaicMakes_WhenStored_ThenItIsABadRequestSayingWhy(string _, string id,
        string body, string error)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, device.Access.Token);
        var before = await KeysOfAsync(server, device.AccountId);

        // Act
        var (status, answer) = await SendAsync(server, HttpMethod.Put, $"{KeysRoute}/{id}", device.Access.Token, body);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal([error], Errors(answer));
        Assert.Equal(before.Count, (await KeysOfAsync(server, device.AccountId)).Count);
    }

    [FunctionalFact]
    public async Task GivenNoAccessToken_WhenAKeyIsStored_ThenItIsUnauthorized()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, _) = await PutKeyAsync(server, null, Guid.NewGuid(), ProjectKey());

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [FunctionalFact]
    public async Task GivenABodyOverTheLimit_WhenAKeyIsStored_ThenItIsTooLarge()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await CreateVaultAsync(server, device.Access.Token);

        // Act
        var (status, _) = await PutKeyAsync(server, device.Access.Token, Guid.NewGuid(),
            ProjectKey(RandomBytes(20_000)));

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);
    }
}
