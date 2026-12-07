using System.Net;
using System.Text;
using System.Text.Json;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sessions;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.WebApi.Controllers;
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
///     UC-15, end to end on the server: devices of one account upload revisions through <c>PUT /api/items/{id}</c>, read
///     the change feed through <c>GET /api/changes</c> and download items through <c>GET /api/items/{id}/content</c>, on
///     the real database and storage volume; the other devices are told <c>ItemsChanged</c> on their live connections.
/// </summary>
public class ItemsControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private static readonly byte[] s_ciphertext = Encoding.UTF8.GetBytes("opaque ciphertext of a note, 0123456789");

    private readonly RecordingLoggerProvider _logs = new();

    private WebApiHost<Program> Start() => StartServer(options => options.LoggerProviders.Add(_logs));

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

    private static HubConnection Connect(WebApiHost<Program> server, string token) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(server.Server.BaseAddress, SyncHub.Path), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();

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

    private static string[] StoredFiles(FunctionalFixture fixture, Guid accountId)
    {
        var directory = Path.Combine(fixture.StorageRoot, "items", accountId.ToString("N"));

        return Directory.Exists(directory) ? Directory.GetFiles(directory) : [];
    }

    private void NothingSecretWasLogged(params string[] values) =>
        Assert.All(_logs.Entries, entry => Assert.All(values, value =>
            Assert.False(entry.ToString().Contains(value, StringComparison.Ordinal),
                "A log entry holds a token, an identifier or a content.")));

    [FunctionalFact]
    public async Task GivenANewItem_WhenADeviceUploadsItAndAnotherDownloadsIt_ThenTheBytesAndWhatVerifiesThemComeBack()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var laptop = await SignInDeviceAsync(server, identity);
        var phone = await SignInDeviceAsync(server, identity);
        var key = await ContentKeyAsync(server, laptop.DeviceId);
        var itemId = Guid.NewGuid();

        // Act
        var upload = await UploadAsync(server, laptop.Access.Token, itemId, s_ciphertext, key);
        var (status, body, response) = await DownloadAsync(server, phone.Access.Token, itemId);

        // Assert
        Assert.Equal(HttpStatusCode.OK, upload.Status);
        Assert.Equal(ItemMessages.RevisionStored, upload.Body.GetProperty("messages")[0].GetString());
        Assert.Equal(1, upload.Data.GetProperty("revision").GetInt64());
        Assert.Equal(s_ciphertext.Length, upload.Data.GetProperty("size").GetInt64());
        Assert.Contains("no-store", upload.Response.Headers.CacheControl!.ToString());
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(s_ciphertext, body);
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("1", response.Headers.GetValues(ItemHeaders.Revision).Single());
        Assert.Equal(key.ToString(), response.Headers.GetValues(ItemHeaders.ContentKey).Single());
        Assert.Equal(laptop.DeviceId.ToString(), response.Headers.GetValues(ItemHeaders.Device).Single());
        Assert.Equal(Signature, response.Headers.GetValues(ItemHeaders.Signature).Single());
        Assert.False(response.Headers.Contains(ItemHeaders.BaseRevision));
        Assert.False(response.Headers.Contains(ItemHeaders.TrashedAt));
        // The volume holds what the device sent, encrypted as it was, under the account, and nothing else.
        var file = Assert.Single(StoredFiles(Fixture, laptop.AccountId));
        Assert.Equal(s_ciphertext, await File.ReadAllBytesAsync(file, Token));
        var stored = await QueryDatabaseAsync(server, database => database.Accounts.AsNoTracking()
            .SingleAsync(x => x.PublicId == laptop.AccountId, Token));
        Assert.Equal(s_ciphertext.Length, stored.StoredBytes);
        NothingSecretWasLogged(laptop.Access.Token, itemId.ToString(), key.ToString(), Signature, "opaque ciphertext");
    }

    [FunctionalFact]
    public async Task GivenAnItem_WhenARevisionOnTheCurrentOneIsUploadedAndThenOneOnTheOldBase_ThenTheLateOneIsAConflict()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var laptop = await SignInDeviceAsync(server, identity);
        var phone = await SignInDeviceAsync(server, identity);
        var key = await ContentKeyAsync(server, laptop.DeviceId);
        var itemId = Guid.NewGuid();
        await UploadAsync(server, laptop.Access.Token, itemId, [1, 2, 3], key);
        var trashedAt = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

        // Act
        var first = await UploadAsync(server, laptop.Access.Token, itemId, [4, 5], key, baseRevision: 1,
            trashedAt: trashedAt);
        var late = await UploadAsync(server, phone.Access.Token, itemId, [6], key, baseRevision: 1);

        // Assert
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(2, first.Data.GetProperty("revision").GetInt64());
        Assert.Equal(HttpStatusCode.Conflict, late.Status);
        Assert.Equal([ItemMessages.RevisionStale], late.Errors);
        Assert.Equal(2, late.Data.GetProperty("currentRevision").GetInt64());
        var (_, body, response) = await DownloadAsync(server, phone.Access.Token, itemId);
        Assert.Equal([4, 5], body);
        Assert.Equal("1", response.Headers.GetValues(ItemHeaders.BaseRevision).Single());
        Assert.Equal(trashedAt, DateTimeOffset.Parse(response.Headers.GetValues(ItemHeaders.TrashedAt).Single(),
            System.Globalization.CultureInfo.InvariantCulture));
        // Only the current revision's content is kept (FR-SY-12).
        Assert.Equal([4, 5], await File.ReadAllBytesAsync(Assert.Single(StoredFiles(Fixture, laptop.AccountId)), Token));
    }

    [FunctionalFact]
    public async Task GivenATrashTimeWrittenInAnotherTimeZone_WhenUploaded_ThenItIsStoredAsThatInstant()
    {
        // Arrange: a device whose clock writes its zone's offset; only the instant counts, for the purge too (UC-53).
        var server = Start();
        var laptop = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, laptop.DeviceId);
        var itemId = Guid.NewGuid();
        await UploadAsync(server, laptop.Access.Token, itemId, [1, 2, 3], key);
        var trashedAt = new DateTimeOffset(2026, 12, 5, 19, 0, 0, 123, TimeSpan.FromHours(9));

        // Act
        var trashed = await UploadAsync(server, laptop.Access.Token, itemId, [4, 5], key, baseRevision: 1,
            trashedAt: trashedAt);

        // Assert
        Assert.Equal(HttpStatusCode.OK, trashed.Status);
        var (_, _, response) = await DownloadAsync(server, laptop.Access.Token, itemId);
        var stored = DateTimeOffset.Parse(response.Headers.GetValues(ItemHeaders.TrashedAt).Single(),
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(trashedAt.UtcDateTime, stored.UtcDateTime);
        var change = Assert.Single((await ChangesAsync(server, laptop.Access.Token, 1)).Data.GetProperty("changes")
            .EnumerateArray());
        Assert.Equal(trashedAt, change.GetProperty("trashedAt").GetDateTimeOffset());
    }

    [FunctionalFact]
    public async Task GivenChangesToSeveralItems_WhenTheFeedIsReadPageByPage_ThenRevisionsAreAccountWideAndEachItemOnce()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var other = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        var otherKey = await ContentKeyAsync(server, other.DeviceId);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        await UploadAsync(server, device.Access.Token, a, [1], key);
        await UploadAsync(server, device.Access.Token, b, [2], key);
        await UploadAsync(server, other.Access.Token, Guid.NewGuid(), [9], otherKey);
        await UploadAsync(server, device.Access.Token, a, [3], key, baseRevision: 1);
        await UploadAsync(server, device.Access.Token, c, [4, 4], key);

        // Act
        var page1 = await ChangesAsync(server, device.Access.Token, limit: 2);
        var page2 = await ChangesAsync(server, device.Access.Token, page1.Data.GetProperty("cursor").GetInt64(), 2);
        var all = await ChangesAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, page1.Status);
        Assert.Equal([(b, 2L), (a, 3L)], Changes(page1));
        Assert.True(page1.Data.GetProperty("more").GetBoolean());
        Assert.Equal([(c, 4L)], Changes(page2));
        Assert.False(page2.Data.GetProperty("more").GetBoolean());
        Assert.Equal(4, page2.Data.GetProperty("cursor").GetInt64());
        Assert.Equal(3, Changes(all).Count);
        var change = all.Data.GetProperty("changes")[2];
        Assert.Equal(key, change.GetProperty("contentKeyId").GetGuid());
        Assert.Equal(2, change.GetProperty("size").GetInt64());
        Assert.Equal(JsonValueKind.Null, change.GetProperty("trashedAt").ValueKind);
        // The other account's item is in its own feed, numbered from 1.
        Assert.Equal(1, Changes(await ChangesAsync(server, other.Access.Token)).Single().Revision);
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangesAsync(server, device.Access.Token, limit: 1001)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangesAsync(server, device.Access.Token, since: -1)).Status);
    }

    private static List<(Guid Id, long Revision)> Changes(Answer answer) =>
    [
        .. answer.Data.GetProperty("changes").EnumerateArray()
            .Select(change => (change.GetProperty("id").GetGuid(), change.GetProperty("revision").GetInt64()))
    ];

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItUploadsReadsAndTrashes_ThenItIsHeldToItsProjectsAndCannotDelete()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var laptop = await SignInDeviceAsync(server, identity);
        var agentDevice = await SignInDeviceAsync(server, identity);
        var agent = await AgentTokenAsync(server, agentDevice);
        var personal = await ContentKeyAsync(server, laptop.DeviceId);
        var project = await ContentKeyAsync(server, laptop.DeviceId, ContentKeyKind.Project);
        await GrantAsync(server, agentDevice.DeviceId, project);
        var personalItem = Guid.NewGuid();
        var projectItem = Guid.NewGuid();
        await UploadAsync(server, laptop.Access.Token, personalItem, [1], personal);

        // Act
        var outside = await UploadAsync(server, agent, Guid.NewGuid(), [2], personal);
        var overPersonal = await UploadAsync(server, agent, personalItem, [2], project, baseRevision: 1);
        var own = await UploadAsync(server, agent, projectItem, [3], project);
        var trashing = await UploadAsync(server, agent, projectItem, [3], project, baseRevision: 2,
            trashedAt: DateTimeOffset.UtcNow);
        var feed = await ChangesAsync(server, agent);
        var (readPersonal, _, _) = await DownloadAsync(server, agent, personalItem);
        var (readProject, body, _) = await DownloadAsync(server, agent, projectItem);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, outside.Status);
        Assert.Equal([ItemMessages.AgentDeviceOutsideProjects], outside.Errors);
        Assert.Equal(HttpStatusCode.Forbidden, overPersonal.Status);
        Assert.Equal(HttpStatusCode.OK, own.Status);
        Assert.Equal(HttpStatusCode.Forbidden, trashing.Status);
        Assert.Equal([ItemMessages.AgentDeviceCannotDelete], trashing.Errors);
        Assert.Equal([(projectItem, 2L)], Changes(feed));
        Assert.Equal(HttpStatusCode.Forbidden, readPersonal);
        Assert.Equal(HttpStatusCode.OK, readProject);
        Assert.Equal([3], body);
    }

    [FunctionalFact]
    public async Task GivenAnItemLimit_WhenALargerItemIsUploaded_ThenItIs413WithTheLimitAndNothingIsStored()
    {
        // Arrange
        Env.Set("MOSAIC_QUOTA_ITEM_BYTES", "8");
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);

        // Act
        var answer = await UploadAsync(server, device.Access.Token, Guid.NewGuid(), new byte[9], key);
        var fits = await UploadAsync(server, device.Access.Token, Guid.NewGuid(), new byte[8], key);

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, answer.Status);
        Assert.Equal([ItemMessages.ItemTooLarge], answer.Errors);
        Assert.Equal(8, answer.Data.GetProperty("itemBytes").GetInt64());
        Assert.Equal(9, answer.Data.GetProperty("size").GetInt64());
        Assert.False(answer.Data.GetProperty("paymentsEnabled").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, fits.Status);
        Assert.Single(StoredFiles(Fixture, device.AccountId));
    }

    [FunctionalFact]
    public async Task GivenAQuota_WhenAnUploadWouldPassIt_ThenItIs413WithTheUseAndTheQuota()
    {
        // Arrange
        Env.Set("MOSAIC_QUOTA_ACCOUNT_BYTES", "10");
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        var itemId = Guid.NewGuid();
        await UploadAsync(server, device.Access.Token, itemId, new byte[6], key);

        // Act
        var past = await UploadAsync(server, device.Access.Token, Guid.NewGuid(), new byte[5], key);
        var replacing = await UploadAsync(server, device.Access.Token, itemId, new byte[10], key, baseRevision: 1);

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, past.Status);
        Assert.Equal([ItemMessages.QuotaExceeded], past.Errors);
        Assert.Equal(6, past.Data.GetProperty("storedBytes").GetInt64());
        Assert.Equal(10, past.Data.GetProperty("quotaBytes").GetInt64());
        // A revision replaces the one before it, so the quota counts only the new one.
        Assert.Equal(HttpStatusCode.OK, replacing.Status);
        Assert.Single(StoredFiles(Fixture, device.AccountId));
    }

    [FunctionalFact]
    public async Task GivenTheHostedServerAndNoSubscription_WhenADeviceUploads_ThenItIs402AndNothingIsStored()
    {
        // Arrange
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);

        // Act
        var answer = await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [1], key);

        // Assert
        Assert.Equal(HttpStatusCode.PaymentRequired, answer.Status);
        Assert.Equal([ItemMessages.SubscriptionRequired], answer.Errors);
        Assert.True(answer.Data.GetProperty("paymentsEnabled").GetBoolean());
        Assert.Empty(StoredFiles(Fixture, device.AccountId));
    }

    [FunctionalTheory]
    [InlineData("Mosaic-Base-Revision", "one")]
    [InlineData("Mosaic-Trashed-At", "yesterday")]
    [InlineData("Mosaic-Signature", "AAAA")]
    public async Task GivenAMalformedHeader_WhenADeviceUploads_ThenItIs400(string header, string value)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/items/{Guid.NewGuid()}");
        request.Content = new ByteArrayContent([1]);
        request.Headers.Authorization = new("Bearer", device.Access.Token);
        request.Headers.Add(ItemHeaders.ContentKey, key.ToString());
        request.Headers.TryAddWithoutValidation(header, value);

        if (header != ItemHeaders.Signature)
        {
            request.Headers.Add(ItemHeaders.Signature, Signature);
        }

        // Act
        var response = await server.Client.SendAsync(request, Token);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(StoredFiles(Fixture, device.AccountId));
    }

    [FunctionalFact]
    public async Task GivenNoValidAccessToken_WhenAnySyncEndpointIsCalled_ThenItIs401()
    {
        // Arrange
        var server = Start();

        // Act
        var upload = await UploadAsync(server, null, Guid.NewGuid(), [1], Guid.NewGuid());
        var feed = await ChangesAsync(server, "not-a-token");
        var (download, _, _) = await DownloadAsync(server, null, Guid.NewGuid());

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, upload.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, feed.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, download);
    }

    [FunctionalFact]
    public async Task GivenAnotherAccountsItem_WhenADeviceDownloadsOrOverwritesIt_ThenItIsNotFoundOrAConflictAndUntouched()
    {
        // Arrange
        var server = Start();
        var owner = await SignInDeviceAsync(server);
        var stranger = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, owner.DeviceId);
        var strangerKey = await ContentKeyAsync(server, stranger.DeviceId);
        var itemId = Guid.NewGuid();
        await UploadAsync(server, owner.Access.Token, itemId, [1], key);

        // Act
        var (download, _, _) = await DownloadAsync(server, stranger.Access.Token, itemId);
        var withOwnersKey = await UploadAsync(server, stranger.Access.Token, Guid.NewGuid(), [2], key);
        var ownCopy = await UploadAsync(server, stranger.Access.Token, itemId, [2], strangerKey);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, download);
        Assert.Equal(HttpStatusCode.BadRequest, withOwnersKey.Status);
        Assert.Equal([ItemMessages.ContentKeyUnknown], withOwnersKey.Errors);
        // Item identifiers are the vault's own: the same one in another vault is another item.
        Assert.Equal(HttpStatusCode.OK, ownCopy.Status);
        var (_, body, _) = await DownloadAsync(server, owner.Access.Token, itemId);
        Assert.Equal([1], body);
    }

    [FunctionalFact]
    public async Task GivenDevicesConnectedLive_WhenOneUploads_ThenTheOthersThatMayReceiveItAreToldItemsChanged()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var laptop = await SignInDeviceAsync(server, identity);
        var phone = await SignInDeviceAsync(server, identity);
        var projectAgentDevice = await SignInDeviceAsync(server, identity);
        var otherAgentDevice = await SignInDeviceAsync(server, identity);
        var projectAgent = await AgentTokenAsync(server, projectAgentDevice);
        var otherAgent = await AgentTokenAsync(server, otherAgentDevice);
        var personal = await ContentKeyAsync(server, laptop.DeviceId);
        var project = await ContentKeyAsync(server, laptop.DeviceId, ContentKeyKind.Project);
        await GrantAsync(server, projectAgentDevice.DeviceId, project);
        var stranger = await SignInDeviceAsync(server);

        var told = new Dictionary<string, List<JsonElement>>();
        var connections = new List<HubConnection>();

        foreach (var (name, token) in new[]
                 {
                     ("laptop", laptop.Access.Token), ("phone", phone.Access.Token), ("project-agent", projectAgent),
                     ("other-agent", otherAgent), ("stranger", stranger.Access.Token)
                 })
        {
            var connection = Connect(server, token);
            var received = new List<JsonElement>();
            told[name] = received;
            connection.On<JsonElement>(SyncHubLiveConnections.ItemsChanged, payload =>
            {
                lock (received)
                {
                    received.Add(payload);
                }
            });
            await connection.StartAsync(Token);
            connections.Add(connection);
        }

        await ConnectedAsync(server, laptop.AccountId, 4);
        var personalItem = Guid.NewGuid();
        var projectItem = Guid.NewGuid();

        try
        {
            // Act
            await UploadAsync(server, laptop.Access.Token, personalItem, [1], personal);
            await UploadAsync(server, laptop.Access.Token, projectItem, [2], project);
            var deadline = DateTime.UtcNow.AddSeconds(10);

            while (DateTime.UtcNow < deadline && (Count("phone") < 2 || Count("project-agent") < 1))
            {
                await Task.Delay(50, Token);
            }

            // Give a message that should not arrive the time to.
            await Task.Delay(500, Token);

            // Assert
            Assert.Equal([(personalItem, 1L), (projectItem, 2L)], Told("phone"));
            Assert.Equal([(projectItem, 2L)], Told("project-agent"));
            Assert.Empty(Told("laptop"));
            Assert.Empty(Told("other-agent"));
            Assert.Empty(Told("stranger"));
        }
        finally
        {
            foreach (var connection in connections)
            {
                await connection.DisposeAsync();
            }
        }

        int Count(string name)
        {
            lock (told[name])
            {
                return told[name].Count;
            }
        }

        List<(Guid, long)> Told(string name)
        {
            lock (told[name])
            {
                return
                [
                    .. told[name].SelectMany(payload => payload.GetProperty("items").EnumerateArray())
                        .Select(item => (item.GetProperty("id").GetGuid(), item.GetProperty("revision").GetInt64()))
                ];
            }
        }
    }

    [FunctionalFact]
    public async Task GivenTwoDevicesUploadingTheSameNewItemAtOnce_WhenBothSave_ThenOneIsStoredAndTheOtherIsAConflict()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var laptop = await SignInDeviceAsync(server, identity);
        var phone = await SignInDeviceAsync(server, identity);
        var key = await ContentKeyAsync(server, laptop.DeviceId);
        var itemId = Guid.NewGuid();

        // Act
        var answers = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(i =>
                UploadAsync(server, (i % 2 == 0 ? laptop : phone).Access.Token, itemId, [(byte)i], key)));

        // Assert
        Assert.Single(answers, answer => answer.Status == HttpStatusCode.OK);
        Assert.All(answers.Where(answer => answer.Status != HttpStatusCode.OK),
            answer => Assert.Equal(HttpStatusCode.Conflict, answer.Status));
        Assert.Single(StoredFiles(Fixture, laptop.AccountId));
        var feed = await ChangesAsync(server, laptop.Access.Token);
        Assert.Equal([(itemId, 1L)], Changes(feed));
    }

    [FunctionalFact]
    public async Task GivenManyUploadsToDifferentItemsAtOnce_WhenTheyAllSave_ThenTheirNumbersAreDistinctAndTheFeedHasThemAll()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToList();

        // Act
        var answers = await Task.WhenAll(ids.Select(id => UploadAsync(server, device.Access.Token, id, [1], key)));

        // Assert
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.Status));
        Assert.Equal([1L, 2L, 3L, 4L],
            answers.Select(answer => answer.Data.GetProperty("revision").GetInt64()).Order());
        Assert.Equal(ids.Order(), Changes(await ChangesAsync(server, device.Access.Token)).Select(x => x.Id).Order());
    }
}
