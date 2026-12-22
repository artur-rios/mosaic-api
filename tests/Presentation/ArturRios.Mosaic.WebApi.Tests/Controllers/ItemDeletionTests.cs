using System.Net;
using System.Text;
using System.Text.Json;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Enums;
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
using static ArturRios.Mosaic.WebApi.Tests.Support.ItemRequests;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-52, end to end on the server: a full device deletes an item in the Trash through <c>DELETE /api/items/{id}</c>;
///     its content leaves the storage volume, its revision the database and its size the account's stored total; the
///     change feed lists its tombstone for the other devices, which are told <c>ItemsChanged</c>.
/// </summary>
public class ItemDeletionTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private static readonly byte[] s_ciphertext = Encoding.UTF8.GetBytes("opaque ciphertext of a deleted note, 0123");
    private static readonly DateTimeOffset s_trashedAt = new(2026, 12, 6, 9, 30, 0, TimeSpan.Zero);

    private readonly RecordingLoggerProvider _logs = new();

    private WebApiHost<Program> Start() => StartServer(options => options.LoggerProviders.Add(_logs));

    private static string[] StoredFiles(FunctionalFixture fixture, Guid accountId)
    {
        var directory = Path.Combine(fixture.StorageRoot, "items", accountId.ToString("N"));

        return Directory.Exists(directory) ? Directory.GetFiles(directory) : [];
    }

    /// <summary>Uploads a new item, then its revision putting it in the Trash: revision 2 of a new account.</summary>
    private static async Task<Guid> TrashedAsync(WebApiHost<Program> server, SignedInDevice device, Guid key)
    {
        var itemId = Guid.NewGuid();
        var created = await UploadAsync(server, device.Access.Token, itemId, s_ciphertext, key);
        var trashed = await UploadAsync(server, device.Access.Token, itemId, s_ciphertext, key,
            created.Data.GetProperty("revision").GetInt64(), s_trashedAt);
        Assert.Equal(HttpStatusCode.OK, trashed.Status);

        return itemId;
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

    private void NothingSecretWasLogged(params string[] values) =>
        Assert.All(_logs.Entries, entry => Assert.All(values, value =>
            Assert.False(entry.ToString().Contains(value, StringComparison.Ordinal),
                "A log entry holds a token, an identifier or a content.")));

    [FunctionalFact]
    public async Task GivenAnItemInTheTrash_WhenAFullDeviceDeletesIt_ThenItsContentRevisionAndBytesGoAndTheFeedSaysSo()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var laptop = await SignInDeviceAsync(server, identity);
        var phone = await SignInDeviceAsync(server, identity);
        var key = await ContentKeyAsync(server, laptop.DeviceId);
        var kept = Guid.NewGuid();
        await UploadAsync(server, laptop.Access.Token, kept, [1, 2, 3], key);
        var itemId = await TrashedAsync(server, laptop, key);
        Assert.Equal(2, StoredFiles(Fixture, laptop.AccountId).Length);

        // Act
        var deletion = await DeleteAsync(server, laptop.Access.Token, itemId);

        // Assert
        Assert.Equal(HttpStatusCode.OK, deletion.Status);
        Assert.Equal([ItemMessages.ItemDeletedPermanently],
            deletion.Body.GetProperty("messages").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(itemId, deletion.Data.GetProperty("id").GetGuid());
        Assert.Equal(4, deletion.Data.GetProperty("revision").GetInt64());
        Assert.Contains("no-store", deletion.Response.Headers.CacheControl!.ToString());
        // Its content is gone from the volume, its revision from the database, its size from the stored total.
        Assert.Single(StoredFiles(Fixture, laptop.AccountId));
        var (account, revisions, tombstone) = await QueryDatabaseAsync(server, async database => (
            await database.Accounts.AsNoTracking().SingleAsync(x => x.PublicId == laptop.AccountId, Token),
            await database.Set<ArturRios.Mosaic.Domain.Entities.Revision>().AsNoTracking()
                .CountAsync(x => x.Item.Account.PublicId == laptop.AccountId, Token),
            await database.Items.AsNoTracking().SingleAsync(x => x.PublicId == itemId, Token)));
        Assert.Equal(3, account.StoredBytes);
        Assert.Equal(1, revisions);
        Assert.Equal(0, tombstone.Size);
        Assert.NotNull(tombstone.DeletedAt);
        // Another device, offline since revision 2, learns of it from the feed; its content cannot be read any more.
        var feed = await ChangesAsync(server, phone.Access.Token, 2);
        var change = Assert.Single(feed.Data.GetProperty("changes").EnumerateArray());
        Assert.Equal(itemId, change.GetProperty("id").GetGuid());
        Assert.Equal(4, change.GetProperty("revision").GetInt64());
        Assert.Equal(JsonValueKind.String, change.GetProperty("deletedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, change.GetProperty("trashedAt").ValueKind);
        var (download, _, _) = await DownloadAsync(server, phone.Access.Token, itemId);
        Assert.Equal(HttpStatusCode.NotFound, download);
        NothingSecretWasLogged(laptop.Access.Token, itemId.ToString(), key.ToString(), "opaque ciphertext");
    }

    [FunctionalFact]
    public async Task GivenADeletedItem_WhenItIsDeletedAgainOrARevisionIsUploadedOverIt_ThenItIsNotFoundOrGone()
    {
        // Arrange
        var server = Start();
        var laptop = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, laptop.DeviceId);
        var itemId = await TrashedAsync(server, laptop, key);
        await DeleteAsync(server, laptop.Access.Token, itemId);

        // Act
        var again = await DeleteAsync(server, laptop.Access.Token, itemId);
        var restoring = await UploadAsync(server, laptop.Access.Token, itemId, s_ciphertext, key, 2);
        var recreating = await UploadAsync(server, laptop.Access.Token, itemId, s_ciphertext, key);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, again.Status);
        Assert.Equal([ItemMessages.ItemNotFound], again.Errors);
        Assert.Equal(HttpStatusCode.Gone, restoring.Status);
        Assert.Equal([ItemMessages.ItemDeleted], restoring.Errors);
        Assert.Equal(HttpStatusCode.Gone, recreating.Status);
        Assert.Empty(StoredFiles(Fixture, laptop.AccountId));
    }

    [FunctionalFact]
    public async Task GivenAnItemOutOfTheTrash_WhenItIsDeleted_ThenItIsAConflictWithItsRevisionAndUntouched()
    {
        // Arrange: another device restored it before this deletion arrived.
        var server = Start();
        var laptop = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, laptop.DeviceId);
        var itemId = await TrashedAsync(server, laptop, key);
        await UploadAsync(server, laptop.Access.Token, itemId, s_ciphertext, key, 2);

        // Act
        var deletion = await DeleteAsync(server, laptop.Access.Token, itemId);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, deletion.Status);
        Assert.Equal([ItemMessages.ItemNotInTrash], deletion.Errors);
        Assert.Equal(3, deletion.Data.GetProperty("currentRevision").GetInt64());
        var (download, body, _) = await DownloadAsync(server, laptop.Access.Token, itemId);
        Assert.Equal(HttpStatusCode.OK, download);
        Assert.Equal(s_ciphertext, body);
    }

    [FunctionalFact]
    public async Task GivenAnotherAccountsItem_WhenADeviceDeletesIt_ThenItIsNotFoundAndUntouched()
    {
        // Arrange
        var server = Start();
        var owner = await SignInDeviceAsync(server);
        var stranger = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, owner.DeviceId);
        await ContentKeyAsync(server, stranger.DeviceId);
        var itemId = await TrashedAsync(server, owner, key);

        // Act
        var deletion = await DeleteAsync(server, stranger.Access.Token, itemId);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, deletion.Status);
        Assert.Equal([ItemMessages.ItemNotFound], deletion.Errors);
        Assert.Single(StoredFiles(Fixture, owner.AccountId));
        var (download, _, _) = await DownloadAsync(server, owner.Access.Token, itemId);
        Assert.Equal(HttpStatusCode.OK, download);
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItDeletesAnItemOfItsProject_ThenItIs403AndTheItemStays()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var laptop = await SignInDeviceAsync(server, identity);
        var agentDevice = await SignInDeviceAsync(server, identity);
        var project = await ContentKeyAsync(server, laptop.DeviceId, ContentKeyKind.Project);
        await GrantAsync(server, agentDevice.DeviceId, project);
        var agent = await AgentTokenAsync(server, agentDevice);
        var itemId = await TrashedAsync(server, laptop, project);

        // Act
        var deletion = await DeleteAsync(server, agent, itemId);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, deletion.Status);
        Assert.Equal([ItemMessages.AgentDeviceCannotDelete], deletion.Errors);
        Assert.Single(StoredFiles(Fixture, laptop.AccountId));
    }

    [FunctionalFact]
    public async Task GivenNoValidAccessToken_WhenAnItemIsDeleted_ThenItIs401()
    {
        // Arrange
        var server = Start();

        // Act
        var anonymous = await DeleteAsync(server, null, Guid.NewGuid());
        var forged = await DeleteAsync(server, "not-a-token", Guid.NewGuid());

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, forged.Status);
    }

    [FunctionalFact]
    public async Task GivenDevicesConnectedLive_WhenOneDeletesAnItem_ThenTheOthersAreToldItsDeletionsNumber()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var laptop = await SignInDeviceAsync(server, identity);
        var phone = await SignInDeviceAsync(server, identity);
        var key = await ContentKeyAsync(server, laptop.DeviceId);
        var itemId = await TrashedAsync(server, laptop, key);
        var told = new List<(Guid, long)>();
        var toldLaptop = new List<(Guid, long)>();
        await using var phoneConnection = Connect(server, phone.Access.Token, told);
        await using var laptopConnection = Connect(server, laptop.Access.Token, toldLaptop);
        await phoneConnection.StartAsync(Token);
        await laptopConnection.StartAsync(Token);
        await ConnectedAsync(server, laptop.AccountId, 2);

        // Act
        await DeleteAsync(server, laptop.Access.Token, itemId);
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline && Count(told) < 1)
        {
            await Task.Delay(50, Token);
        }

        // Give a message that should not arrive the time to.
        await Task.Delay(500, Token);

        // Assert
        lock (told)
        {
            Assert.Equal([(itemId, 3L)], told);
        }

        Assert.Equal(0, Count(toldLaptop));
    }

    [FunctionalFact]
    public async Task GivenTheApiDescription_WhenItIsRead_ThenItDescribesDeletingAnItemWithEveryAnswer()
    {
        // Arrange
        var server = Start();

        // Act
        var response = await server.Client.GetAsync("/swagger/v1/swagger.json", Token);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var delete = document.RootElement.GetProperty("paths").GetProperty("/api/items/{id}").GetProperty("delete");
        Assert.Equal(["200", "401", "403", "404", "409", "503"],
            delete.GetProperty("responses").EnumerateObject().Select(x => x.Name).Order());
    }

    private static int Count(List<(Guid, long)> received)
    {
        lock (received)
        {
            return received.Count;
        }
    }

    private static HubConnection Connect(WebApiHost<Program> server, string token, List<(Guid, long)> received)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.Server.BaseAddress, SyncHub.Path), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
        connection.On<JsonElement>(SyncHubLiveConnections.ItemsChanged, payload =>
        {
            lock (received)
            {
                received.AddRange(payload.GetProperty("items").EnumerateArray()
                    .Select(item => (item.GetProperty("id").GetGuid(), item.GetProperty("revision").GetInt64())));
            }
        });

        return connection;
    }

    private static async Task ConnectedAsync(WebApiHost<Program> server, Guid accountId, int count)
    {
        var connections = server.Services.GetRequiredService<SyncHubConnections>();
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline && connections.Of(accountId).Count < count)
        {
            await Task.Delay(50, Token);
        }

        Assert.Equal(count, connections.Of(accountId).Count);
    }
}
