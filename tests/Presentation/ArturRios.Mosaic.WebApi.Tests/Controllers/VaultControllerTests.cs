using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.WebApi.Controllers;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-09, end to end on the server: a full device stores its account's passphrase and recovery envelopes and its first
///     content keys through <c>POST /api/vault</c> (FR-VK-03), exactly as it sent them, which nothing on the server can
///     read; a second vault is refused with 409, two devices racing included (AF-03); an agent device is refused; an
///     account reaches only its own vault; and a later sign-in says the account has a vault.
/// </summary>
public class VaultControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string VaultRoute = "/api/vault";
    private const string SignInRoute = "/api/auth/login";
    private const string Password = "correct horse battery staple";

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
        ["passphraseEnvelope"] = Envelope(),
        ["recoveryEnvelope"] = Envelope(),
        ["contentKeys"] = contentKeys.Length == 0 ? [ContentKey()] : contentKeys
    };

    private static async Task<(HttpStatusCode Status, JsonElement Body)> CreateAsync(WebApiHost<Program> server,
        string? accessToken, object? body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, VaultRoute);
        request.Content = body is string text
            ? new StringContent(text, Encoding.UTF8, "application/json")
            : JsonContent.Create(body);

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        var response = await server.Client.SendAsync(request, Token);
        var answer = await response.Content.ReadAsStringAsync(Token);

        return (response.StatusCode, answer.Length == 0 ? default : JsonDocument.Parse(answer).RootElement);
    }

    private static Task<T> InDatabaseAsync<T>(WebApiHost<Program> server, Func<AppDbContext, Task<T>> query) =>
        QueryDatabaseAsync(server, query);

    private static async Task<long> AccountIdAsync(WebApiHost<Program> server, Guid accountId) =>
        await InDatabaseAsync(server, database => database.Accounts.Where(x => x.PublicId == accountId)
            .Select(x => x.Id).SingleAsync(Token));

    private void NothingWasLogged(params string[] values)
    {
        foreach (var entry in _logs.Entries)
        {
            foreach (var value in values)
            {
                Assert.False(entry.ToString().Contains(value, StringComparison.Ordinal),
                    "A log entry holds what a vault's creation sent.");
            }
        }
    }

    private static IEnumerable<string> Secrets(Dictionary<string, object?> vault) =>
    [
        .. new[] { "passphraseEnvelope", "recoveryEnvelope" }
            .SelectMany(name => new[]
            {
                (string)((Dictionary<string, object?>)vault[name]!)["wrappedKey"]!,
                (string)((Dictionary<string, object?>)vault[name]!)["salt"]!
            }),
        .. ((IEnumerable<Dictionary<string, object?>>)vault["contentKeys"]!).Select(key => (string)key["wrappedKey"]!)
    ];

    [FunctionalFact]
    public async Task GivenASignedInFullDevice_WhenItCreatesTheVault_ThenTheServerStoresExactlyTheWrappedKeysItSent()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var projectKey = Guid.NewGuid();
        var vault = NewVault(ContentKey(), ProjectKey(projectKey));

        // Act
        var (status, body) = await CreateAsync(server, device.Access.Token, vault);

        // Assert
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(VaultMessages.VaultCreated, body.GetProperty("messages")[0].GetString());
        Assert.True(body.GetProperty("data").GetProperty("created").GetBoolean());
        Assert.Equal(2, body.GetProperty("data").GetProperty("contentKeys").GetInt32());

        var accountId = await AccountIdAsync(server, device.AccountId);
        var envelopes = await InDatabaseAsync(server, database => database.VaultEnvelopes
            .Where(x => x.AccountId == accountId).OrderBy(x => x.Kind).ToListAsync(Token));
        var keys = await InDatabaseAsync(server, database => database.ContentKeys
            .Where(x => x.AccountId == accountId).ToListAsync(Token));

        var passphrase = (Dictionary<string, object?>)vault["passphraseEnvelope"]!;
        var recovery = (Dictionary<string, object?>)vault["recoveryEnvelope"]!;
        Assert.Equal([VaultEnvelopeKind.Passphrase, VaultEnvelopeKind.Recovery], envelopes.Select(x => x.Kind));
        Assert.Equal(Convert.FromBase64String((string)passphrase["wrappedKey"]!), envelopes[0].WrappedKey);
        Assert.Equal(Convert.FromBase64String((string)passphrase["salt"]!), envelopes[0].Salt);
        Assert.Equal(Convert.FromBase64String((string)recovery["wrappedKey"]!), envelopes[1].WrappedKey);
        Assert.Equal(Convert.FromBase64String((string)recovery["salt"]!), envelopes[1].Salt);
        Assert.All(envelopes, envelope => Assert.Equal(3, envelope.OpsLimit));
        Assert.All(envelopes, envelope => Assert.Equal(268435456L, envelope.MemLimit));

        var contentKeys = (Dictionary<string, object?>[])vault["contentKeys"]!;
        Assert.Equal(2, keys.Count);
        Assert.All(contentKeys, sent =>
        {
            var stored = Assert.Single(keys, key => key.PublicId == Guid.Parse((string)sent["id"]!));
            Assert.Equal(Convert.FromBase64String((string)sent["wrappedKey"]!), stored.WrappedKey);
            Assert.Equal(Enum.Parse<ContentKeyKind>((string)sent["kind"]!), stored.Kind);
            Assert.Null(stored.RetiredAt);
        });
        NothingWasLogged([.. Secrets(vault)]);
    }

    [FunctionalFact]
    public async Task GivenAnAccountWithAVault_WhenAnotherOfItsDevicesCreatesOne_ThenItIsAConflictAndTheFirstVaultStays()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var first = await SignInDeviceAsync(server, identity);
        var second = await SignInDeviceAsync(server, identity);
        var firstVault = NewVault();
        await CreateAsync(server, first.Access.Token, firstVault);

        // Act
        var (status, body) = await CreateAsync(server, second.Access.Token, NewVault());

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal(VaultMessages.VaultExists, body.GetProperty("errors")[0].GetString());
        var accountId = await AccountIdAsync(server, first.AccountId);
        var stored = await InDatabaseAsync(server, database => database.VaultEnvelopes
            .Where(x => x.AccountId == accountId && x.Kind == VaultEnvelopeKind.Passphrase).SingleAsync(Token));
        Assert.Equal(Convert.FromBase64String(
            (string)((Dictionary<string, object?>)firstVault["passphraseEnvelope"]!)["wrappedKey"]!), stored.WrappedKey);
        Assert.Equal(1, await InDatabaseAsync(server, database => database.ContentKeys
            .CountAsync(x => x.AccountId == accountId, Token)));
    }

    [FunctionalFact]
    public async Task GivenDevicesOfOneAccountRacing_WhenEachCreatesTheVaultAtOnce_ThenExactlyOneSucceedsAndTheOthersAreConflicts()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var devices = new List<string>();

        for (var index = 0; index < 6; index++)
        {
            devices.Add((await SignInDeviceAsync(server, identity)).Access.Token);
        }

        var accountId = await AccountIdAsync(server,
            await InDatabaseAsync(server, database => database.Accounts.Where(x => x.HeimdallIdentityId == identity)
                .Select(x => x.PublicId).SingleAsync(Token)));

        // Act
        var answers = await Task.WhenAll(devices.Select(token => CreateAsync(server, token, NewVault())));

        // Assert
        Assert.Single(answers, answer => answer.Status == HttpStatusCode.Created);
        Assert.All(answers.Where(answer => answer.Status != HttpStatusCode.Created), answer =>
        {
            Assert.Equal(HttpStatusCode.Conflict, answer.Status);
            Assert.Equal(VaultMessages.VaultExists, answer.Body.GetProperty("errors")[0].GetString());
        });
        Assert.Equal(2, await InDatabaseAsync(server, database => database.VaultEnvelopes
            .CountAsync(x => x.AccountId == accountId, Token)));
        Assert.Equal(1, await InDatabaseAsync(server, database => database.ContentKeys
            .CountAsync(x => x.AccountId == accountId, Token)));
    }

    [FunctionalFact]
    public async Task GivenAnotherAccountsVault_WhenThisAccountCreatesItsOwn_ThenEachAccountKeepsOnlyItsOwnKeys()
    {
        // Arrange
        var server = Start();
        var other = await SignInDeviceAsync(server);
        var device = await SignInDeviceAsync(server);
        var sharedKeyId = Guid.NewGuid();
        await CreateAsync(server, other.Access.Token, NewVault(ContentKey(sharedKeyId)));

        // Act
        var (status, _) = await CreateAsync(server, device.Access.Token, NewVault(ContentKey(sharedKeyId)));

        // Assert
        Assert.Equal(HttpStatusCode.Created, status);
        var accountId = await AccountIdAsync(server, device.AccountId);
        var otherId = await AccountIdAsync(server, other.AccountId);
        Assert.Equal(2, await InDatabaseAsync(server, database => database.VaultEnvelopes
            .CountAsync(x => x.AccountId == accountId, Token)));
        Assert.Equal(2, await InDatabaseAsync(server, database => database.VaultEnvelopes
            .CountAsync(x => x.AccountId == otherId, Token)));
        Assert.Equal(2, await InDatabaseAsync(server, database => database.ContentKeys
            .CountAsync(x => x.PublicId == sharedKeyId, Token)));
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItCreatesTheVault_ThenItIsRefusedAndNothingIsStored()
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
        var (status, body) = await CreateAsync(server, agentToken, NewVault());

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(VaultMessages.AgentDeviceCannotCreate, body.GetProperty("errors")[0].GetString());
        var accountId = await AccountIdAsync(server, device.AccountId);
        Assert.False(await InDatabaseAsync(server, database => database.VaultEnvelopes
            .AnyAsync(x => x.AccountId == accountId, Token)));
        Assert.False(await InDatabaseAsync(server, database => database.ContentKeys
            .AnyAsync(x => x.AccountId == accountId, Token)));
    }

    [FunctionalFact]
    public async Task GivenNoAccessToken_WhenAVaultIsCreated_ThenItIsUnauthorized()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, _) = await CreateAsync(server, null, NewVault());

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [FunctionalFact]
    public async Task GivenEnvelopesThatAreNotOnesMosaicMakes_WhenTheVaultIsCreated_ThenItIsABadRequestAndNothingIsStored()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var vault = NewVault();
        ((Dictionary<string, object?>)vault["recoveryEnvelope"]!)["salt"] = "not base64!";

        // Act
        var (status, body) = await CreateAsync(server, device.Access.Token, vault);
        var (emptyStatus, emptyBody) = await CreateAsync(server, device.Access.Token, "{}");

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(VaultMessages.EnvelopeInvalid, body.GetProperty("errors")[0].GetString());
        Assert.Equal(HttpStatusCode.BadRequest, emptyStatus);
        Assert.Equal(VaultMessages.EnvelopesRequired, emptyBody.GetProperty("errors")[0].GetString());
        var accountId = await AccountIdAsync(server, device.AccountId);
        Assert.False(await InDatabaseAsync(server, database => database.VaultEnvelopes
            .AnyAsync(x => x.AccountId == accountId, Token)));
    }

    [FunctionalTheory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task GivenNoPersonalContentKeyOrTwo_WhenTheVaultIsCreated_ThenItIsABadRequestAndNothingIsStored(
        int personalKeys)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var vault = NewVault([ProjectKey(), .. Enumerable.Range(0, personalKeys).Select(_ => ContentKey(Guid.NewGuid()))]);

        // Act
        var (status, body) = await CreateAsync(server, device.Access.Token, vault);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal([VaultMessages.PersonalKeyRequired],
            body.GetProperty("errors").EnumerateArray().Select(error => error.GetString()));
        var accountId = await AccountIdAsync(server, device.AccountId);
        Assert.False(await InDatabaseAsync(server, database => database.VaultEnvelopes
            .AnyAsync(x => x.AccountId == accountId, Token)));
        Assert.False(await InDatabaseAsync(server, database => database.ContentKeys
            .AnyAsync(x => x.AccountId == accountId, Token)));
    }

    [FunctionalTheory]
    [InlineData(null)]
    [InlineData("personal")]
    [InlineData("1")]
    public async Task GivenAContentKeyWithoutAKindMosaicMakes_WhenTheVaultIsCreated_ThenItIsABadRequest(string? kind)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = ContentKey();
        key["kind"] = kind;

        // Act
        var (status, body) = await CreateAsync(server, device.Access.Token, NewVault(key));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(VaultMessages.ContentKeyInvalid, body.GetProperty("errors")[0].GetString());
    }

    [FunctionalFact]
    public async Task GivenABodyOverTheLimit_WhenTheVaultIsCreated_ThenItIsTooLarge()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var body = $"{{\"padding\":\"{new string('a', VaultController.MaximumBodyBytes)}\"}}";

        // Act
        var (status, _) = await CreateAsync(server, device.Access.Token, body);

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);
    }

    [FunctionalFact]
    public async Task GivenAQuotaSmallerThanTheKeys_WhenTheVaultIsCreated_ThenTheKeysAreStoredAndUseNoneOfIt()
    {
        // Arrange
        Env.Set("MOSAIC_QUOTA_ACCOUNT_BYTES", "1");
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, _) = await CreateAsync(server, device.Access.Token, NewVault());

        // Assert
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(0, await InDatabaseAsync(server, database => database.Accounts
            .Where(x => x.PublicId == device.AccountId).Select(x => x.StoredBytes).SingleAsync(Token)));
    }

    [FunctionalFact]
    public async Task GivenAnAccountWhoseVaultWasCreated_WhenTheIdentitySignsInOnAnotherDevice_ThenTheAnswerSaysItHasAVault()
    {
        // Arrange
        var server = Start();
        var email = $"ada.{Guid.NewGuid():N}@example.com";
        Fixture.Heimdall.AddPerson(email, Password, name: "Ada Lovelace");
        var key = Convert.ToBase64String(Enumerable.Repeat((byte)5, 32).ToArray());
        var signIn = new Dictionary<string, object?>
        {
            ["email"] = email,
            ["password"] = Password,
            ["device"] = new Dictionary<string, object?>
            {
                ["name"] = "Ada's laptop",
                ["platform"] = "Linux",
                ["client"] = "App",
                ["encryptionPublicKey"] = key,
                ["signingPublicKey"] = key
            }
        };
        var before = await SignInAsync(server, signIn);
        await CreateAsync(server, before.GetProperty("accessToken").GetString(), NewVault());

        // Act
        var after = await SignInAsync(server, signIn);

        // Assert
        Assert.False(before.GetProperty("hasVault").GetBoolean());
        Assert.True(after.GetProperty("hasVault").GetBoolean());
    }

    private static async Task<JsonElement> SignInAsync(WebApiHost<Program> server, object body)
    {
        var response = await server.Client.PostAsJsonAsync(SignInRoute, body, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)).RootElement.GetProperty("data");
    }
}
