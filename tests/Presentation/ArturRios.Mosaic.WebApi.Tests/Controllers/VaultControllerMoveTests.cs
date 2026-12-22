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
using static ArturRios.Mosaic.WebApi.Tests.Support.ItemRequests;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-55, end to end on the server: a vault moved here carries the previous remote's devices, which every device reads
///     with the device list; a full device records the vault's move away with <c>PUT /api/vault/move</c>, once and
///     idempotently, whatever the subscription (AF-04); and from then on the change feed and every write answer 410 with
///     where it went, while what the server holds is still served for download.
/// </summary>
public class VaultControllerMoveTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string NewServer = "https://mosaic.example.org";

    private readonly RecordingLoggerProvider _logs = new();

    private WebApiHost<Program> Start() => StartServer(options => options.LoggerProviders.Add(_logs));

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

    private static Dictionary<string, object?> NewVault(params object[] formerDevices) => new()
    {
        ["passphraseEnvelope"] = Envelope(),
        ["recoveryEnvelope"] = Envelope(),
        ["contentKeys"] = new[]
        {
            new Dictionary<string, object?>
            {
                ["id"] = Guid.NewGuid().ToString(), ["kind"] = "Personal", ["wrappedKey"] = RandomBytes(73)
            }
        },
        ["formerDevices"] = formerDevices
    };

    private static Dictionary<string, object?> FormerDevice(Guid id, string? name, string kind = "Full") => new()
    {
        ["id"] = id.ToString(),
        ["kind"] = kind,
        ["name"] = name,
        ["signingPublicKey"] = RandomBytes(32)
    };

    private static async Task<Answer> SendAsync(WebApiHost<Program> server, HttpMethod method, string route,
        string? accessToken, object? body = null)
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

        return new Answer(response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement,
            response);
    }

    private static Task<Answer> MoveAsync(WebApiHost<Program> server, string? accessToken, string? kind = "Server",
        string? address = NewServer) =>
        SendAsync(server, HttpMethod.Put, "/api/vault/move", accessToken, new { kind, address });

    /// <summary>A device signed in with a vault: its access token and its personal content key.</summary>
    private static async Task<(SignedInDevice Device, Guid Key)> WithVaultAsync(WebApiHost<Program> server)
    {
        var device = await SignInDeviceAsync(server);
        var created = await SendAsync(server, HttpMethod.Post, "/api/vault", device.Access.Token, NewVault());
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var key = await QueryDatabaseAsync(server, database => database.ContentKeys
            .Where(x => x.Account.PublicId == device.AccountId).Select(x => x.PublicId).SingleAsync(Token));

        return (device, key);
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

    private static void IsMoved(Answer answer)
    {
        Assert.Equal(HttpStatusCode.Gone, answer.Status);
        Assert.Equal([VaultMessages.VaultMoved], answer.Errors);
        Assert.Equal("Server", answer.Data.GetProperty("moved").GetProperty("kind").GetString());
        Assert.Equal(NewServer, answer.Data.GetProperty("moved").GetProperty("address").GetString());
    }

    [FunctionalFact]
    public async Task GivenAVaultMovedHere_WhenItIsCreatedWithFormerDevices_ThenEveryDeviceReadsThemWithTheDeviceList()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var laptop = Guid.NewGuid();
        var removed = Guid.NewGuid();

        // Act
        var created = await SendAsync(server, HttpMethod.Post, "/api/vault", device.Access.Token,
            NewVault(FormerDevice(laptop, "Laptop"), FormerDevice(removed, null, "Agent")));
        var listed = await SendAsync(server, HttpMethod.Get, "/api/devices", device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.Created, created.Status);
        Assert.Equal(HttpStatusCode.OK, listed.Status);
        var former = listed.Data.GetProperty("formerDevices").EnumerateArray()
            .ToDictionary(x => x.GetProperty("id").GetGuid());
        Assert.Equal(2, former.Count);
        Assert.Equal("Laptop", former[laptop].GetProperty("name").GetString());
        Assert.Equal("Full", former[laptop].GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, former[removed].GetProperty("name").ValueKind);
        Assert.Equal(44, former[removed].GetProperty("signingPublicKey").GetString()!.Length);
    }

    [FunctionalFact]
    public async Task GivenAFormerDeviceThatIsThisAccountsDevice_WhenTheVaultIsCreated_ThenItIs400AndNoVaultIsStored()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var created = await SendAsync(server, HttpMethod.Post, "/api/vault", device.Access.Token,
            NewVault(FormerDevice(device.DeviceId, "Laptop")));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, created.Status);
        Assert.Equal([VaultMessages.FormerDeviceIsListed], created.Errors);
        Assert.False(await QueryDatabaseAsync(server, database => database.VaultEnvelopes
            .AnyAsync(x => x.Account.PublicId == device.AccountId, Token)));
    }

    [FunctionalFact]
    public async Task GivenAVault_WhenAFullDeviceRecordsItsMoveTwice_ThenOneMoveIsKeptAndBothAnswersSayWhere()
    {
        // Arrange
        var server = Start();
        var (device, _) = await WithVaultAsync(server);

        // Act
        var first = await MoveAsync(server, device.Access.Token);
        var again = await MoveAsync(server, device.Access.Token);
        var read = await SendAsync(server, HttpMethod.Get, "/api/vault/move", device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal([VaultMessages.VaultMoveAlreadyRecorded],
            again.Body.GetProperty("messages").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(HttpStatusCode.OK, read.Status);
        var moved = read.Data.GetProperty("moved");
        Assert.Equal(NewServer, moved.GetProperty("address").GetString());
        Assert.Equal(device.DeviceId, moved.GetProperty("deviceId").GetGuid());
        Assert.Equal("Functional test device", moved.GetProperty("deviceName").GetString());
        Assert.Equal(first.Data.GetProperty("moved").GetProperty("movedAt").GetDateTimeOffset(),
            moved.GetProperty("movedAt").GetDateTimeOffset());
        Assert.Equal(1, await QueryDatabaseAsync(server, database => database.VaultMoves
            .CountAsync(x => x.Account.PublicId == device.AccountId, Token)));
        Assert.DoesNotContain(_logs.Entries, entry => entry.ToString().Contains(NewServer, StringComparison.Ordinal));
    }

    [FunctionalFact]
    public async Task GivenAMoveRecorded_WhenAnotherMoveIsRecorded_ThenItIs409WithTheMoveThatStands()
    {
        // Arrange
        var server = Start();
        var (device, _) = await WithVaultAsync(server);
        await MoveAsync(server, device.Access.Token);

        // Act
        var other = await MoveAsync(server, device.Access.Token, "Device", null);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, other.Status);
        Assert.Equal([VaultMessages.VaultMovedElsewhere], other.Errors);
        Assert.Equal(NewServer, other.Data.GetProperty("moved").GetProperty("address").GetString());
    }

    [FunctionalFact]
    public async Task GivenAVaultNotMoved_WhenADeviceAsksWhereItWent_ThenItIs404()
    {
        // Arrange
        var server = Start();
        var (device, _) = await WithVaultAsync(server);

        // Act
        var read = await SendAsync(server, HttpMethod.Get, "/api/vault/move", device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, read.Status);
        Assert.Equal([VaultMessages.VaultNotMoved], read.Errors);
    }

    [FunctionalFact]
    public async Task GivenAnAccountWithoutAVault_WhenAMoveIsRecorded_ThenItIs404()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var moved = await MoveAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, moved.Status);
        Assert.Equal([VaultMessages.VaultNotFound], moved.Errors);
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItRecordsAMove_ThenItIs403()
    {
        // Arrange
        var server = Start();
        var (device, _) = await WithVaultAsync(server);
        var agent = await AgentTokenAsync(server, device);

        // Act
        var moved = await MoveAsync(server, agent);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, moved.Status);
        Assert.Equal([VaultMessages.AgentDeviceCannotMove], moved.Errors);
    }

    [FunctionalFact]
    public async Task GivenAnInvalidTarget_WhenAMoveIsRecorded_ThenItIs400()
    {
        // Arrange
        var server = Start();
        var (device, _) = await WithVaultAsync(server);

        // Act
        var moved = await MoveAsync(server, device.Access.Token, "Server", "ftp://mosaic.example.org");

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, moved.Status);
        Assert.Equal([VaultMessages.VaultMoveTargetInvalid], moved.Errors);
    }

    [FunctionalFact]
    public async Task GivenAMovedVault_WhenItsDevicesSyncOrWrite_ThenEachIs410WithWhereItWentAndReadsAreStillServed()
    {
        // Arrange
        var server = Start();
        var (device, key) = await WithVaultAsync(server);
        var item = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(server, device.Access.Token, item, [1, 2, 3], key)).Status);
        await MoveAsync(server, device.Access.Token);
        var stranger = await SignInDeviceAsync(server);

        // Act
        var changes = await ChangesAsync(server, device.Access.Token);
        var upload = await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [4], key);
        var deletion = await DeleteAsync(server, device.Access.Token, item);
        var newKey = await SendAsync(server, HttpMethod.Put, $"/api/keys/{Guid.NewGuid()}", device.Access.Token,
            new { kind = "Project", wrappedKey = RandomBytes(73) });
        var passphrase = await SendAsync(server, HttpMethod.Put, "/api/vault/passphrase-envelope",
            device.Access.Token, new { passphraseEnvelope = Envelope(), replacedWrappedKey = RandomBytes(73) });
        var pairing = await SendAsync(server, HttpMethod.Post, "/api/pairings", device.Access.Token,
            new { deviceKind = "Full" });
        var download = await DownloadAsync(server, device.Access.Token, item);
        var envelopes = await SendAsync(server, HttpMethod.Get, "/api/vault", device.Access.Token);
        var keys = await SendAsync(server, HttpMethod.Get, "/api/keys", device.Access.Token);
        var otherAccount = await ChangesAsync(server, stranger.Access.Token);

        // Assert
        IsMoved(changes);
        IsMoved(upload);
        IsMoved(deletion);
        IsMoved(newKey);
        IsMoved(passphrase);
        IsMoved(pairing);
        Assert.Equal(HttpStatusCode.OK, download.Status);
        Assert.Equal([1, 2, 3], download.Body);
        Assert.Equal(HttpStatusCode.OK, envelopes.Status);
        Assert.Equal(HttpStatusCode.OK, keys.Status);
        Assert.Equal(HttpStatusCode.OK, otherAccount.Status);
    }

    [FunctionalFact]
    public async Task GivenTheHostedServerAndNoSubscription_WhenADeviceRecordsTheMove_ThenItIsRecorded()
    {
        // Arrange
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        var server = Start();
        var (device, key) = await WithVaultAsync(server);
        Assert.Equal(HttpStatusCode.PaymentRequired,
            (await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [1], key)).Status);

        // Act
        var moved = await MoveAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, moved.Status);
    }
}
