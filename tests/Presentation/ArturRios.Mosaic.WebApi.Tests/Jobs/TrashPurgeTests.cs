using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using System.Text.Json;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Infrastructure.Jobs;
using ArturRios.Mosaic.Infrastructure.Storage;
using ArturRios.Mosaic.Shared.Jobs;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Storage;
using ArturRios.Mosaic.WebApi.Hubs;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using static ArturRios.Mosaic.WebApi.Tests.Support.ItemRequests;
using Revision = ArturRios.Mosaic.Domain.Entities.Revision;

namespace ArturRios.Mosaic.WebApi.Tests.Jobs;

/// <summary>
///     UC-53, end to end on the server: the daily job deletes every item of every account put in the Trash more than 30
///     days before it runs, as a device's permanent deletion does (UC-52): its content leaves the storage volume, its
///     revision the database and its size the account's stored total, and the change feed lists its tombstone, which
///     every device is told of. The job is run as the scheduler runs it, on a clock the test holds still.
/// </summary>
public class TrashPurgeTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private static readonly byte[] s_ciphertext = Encoding.UTF8.GetBytes("opaque ciphertext of a purged note, 0123");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 7, 3, 0, 0, TimeSpan.Zero));
    private readonly RecordingLoggerProvider _logs = new();
    private volatile bool _eraseFails;

    private DateTimeOffset Now => _clock.GetUtcNow();

    /// <summary>Starts the server; with <paramref name="failingErase" />, its volume fails to erase while <see cref="_eraseFails" /> is set.</summary>
    private WebApiHost<Program> Start(bool failingErase = false) => StartServer(options =>
    {
        options.TimeProvider = _clock;
        options.LoggerProviders.Add(_logs);

        if (failingErase)
        {
            options.ConfigureServices = services => services.AddSingleton<IContentStorage>(provider =>
                new FailingErase(provider.GetRequiredService<VolumeContentStorage>(), () => _eraseFails));
        }
    });

    private static string[] StoredFiles(FunctionalFixture fixture, Guid accountId)
    {
        var directory = Path.Combine(fixture.StorageRoot, "items", accountId.ToString("N"));

        return Directory.Exists(directory) ? Directory.GetFiles(directory) : [];
    }

    /// <summary>Runs the purge as the scheduler does: the job, in a dependency-injection scope of its own.</summary>
    private static async Task PurgeAsync(WebApiHost<Program> server)
    {
        await using var scope = server.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetServices<IDailyJob>().Single(job => job.Name == "trash-purge").RunAsync(Token);
    }

    /// <summary>Uploads a new item, then its revision putting it in the Trash at <paramref name="trashedAt" />.</summary>
    private static async Task<Guid> TrashedAsync(WebApiHost<Program> server, SignedInDevice device, Guid key,
        DateTimeOffset trashedAt)
    {
        var itemId = Guid.NewGuid();
        var created = await UploadAsync(server, device.Access.Token, itemId, s_ciphertext, key);
        var trashed = await UploadAsync(server, device.Access.Token, itemId, s_ciphertext, key,
            created.Data.GetProperty("revision").GetInt64(), trashedAt);
        Assert.Equal(HttpStatusCode.OK, trashed.Status);

        return itemId;
    }

    private async Task<long> StoredBytesAsync(WebApiHost<Program> server, Guid accountId) =>
        await QueryDatabaseAsync(server, database => database.Accounts.AsNoTracking()
            .Where(x => x.PublicId == accountId).Select(x => x.StoredBytes).SingleAsync(Token));

    private LogEntry Summary() => Assert.Single(_logs.EntriesOf<TrashPurgeJob>(),
        entry => entry.Message.StartsWith("Purged the Trash", StringComparison.Ordinal));

    private void NothingSecretWasLogged(params string[] values) =>
        Assert.All(_logs.Entries, entry => Assert.All(values, value =>
            Assert.False(entry.ToString().Contains(value, StringComparison.Ordinal),
                "A log entry holds a token, an identifier or a content.")));

    [FunctionalFact]
    public async Task GivenItemsOfTwoAccountsInTheTrashForMoreThan30Days_WhenThePurgeRuns_ThenTheyGoAndTheFeedListsTheirTombstones()
    {
        // Arrange
        using var deletions = new PurgeDeletions();
        var server = Start();
        var identity = Guid.NewGuid();
        var laptop = await SignInDeviceAsync(server, identity);
        var phone = await SignInDeviceAsync(server, identity);
        var key = await ContentKeyAsync(server, laptop.DeviceId);
        var other = await SignInDeviceAsync(server);
        var otherKey = await ContentKeyAsync(server, other.DeviceId);
        var live = Guid.NewGuid();
        await UploadAsync(server, laptop.Access.Token, live, [1, 2, 3], key);
        // Revisions 2 and 3: 30 days and a millisecond, written by a device in another time zone.
        var expired = await TrashedAsync(server, laptop, key,
            Now.AddDays(-30).AddMilliseconds(-1).ToOffset(TimeSpan.FromHours(9)));
        var theirs = await TrashedAsync(server, other, otherKey, Now.AddDays(-45));
        Assert.Equal(s_ciphertext.Length + 3, await StoredBytesAsync(server, laptop.AccountId));

        // Act
        await PurgeAsync(server);

        // Assert
        Assert.Single(StoredFiles(Fixture, laptop.AccountId));
        Assert.Empty(StoredFiles(Fixture, other.AccountId));
        Assert.Equal(3, await StoredBytesAsync(server, laptop.AccountId));
        Assert.Equal(0, await StoredBytesAsync(server, other.AccountId));
        var (tombstone, revisions) = await QueryDatabaseAsync(server, async database => (
            await database.Items.AsNoTracking().SingleAsync(x => x.PublicId == expired, Token),
            await database.Set<Revision>().AsNoTracking().CountAsync(x => x.Item.PublicId == expired, Token)));
        Assert.Equal(Now, tombstone.DeletedAt);
        Assert.Equal(4, tombstone.CurrentRevision);
        Assert.Equal(0, tombstone.Size);
        Assert.Equal(0, revisions);
        // The phone, which last synced at revision 3, learns of it from the feed; its content is gone for every device.
        var change = Assert.Single((await ChangesAsync(server, phone.Access.Token, 3)).Data.GetProperty("changes")
            .EnumerateArray());
        Assert.Equal(expired, change.GetProperty("id").GetGuid());
        Assert.Equal(4, change.GetProperty("revision").GetInt64());
        Assert.Equal(JsonValueKind.String, change.GetProperty("deletedAt").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await DownloadAsync(server, laptop.Access.Token, expired)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await DownloadAsync(server, other.Access.Token, theirs)).Status);
        Assert.Equal(HttpStatusCode.OK, (await DownloadAsync(server, phone.Access.Token, live)).Status);
        Assert.Equal(2, Summary().GetProperty("Purged"));
        Assert.Equal(2, deletions.Count("deleted"));
        NothingSecretWasLogged(expired.ToString(), theirs.ToString(), laptop.AccountId.ToString(),
            other.AccountId.ToString(), "opaque ciphertext");
    }

    [FunctionalFact]
    public async Task GivenItemsRestoredFreshInTheTrashOrThereExactly30Days_WhenThePurgeRuns_ThenEachStaysAsItWas()
    {
        // Arrange
        var server = Start();
        var laptop = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, laptop.DeviceId);
        // Put in the Trash 40 days ago, then restored before the job ran (AF-01): the restoring cleared its trash time.
        var restored = await TrashedAsync(server, laptop, key, Now.AddDays(-40));
        await UploadAsync(server, laptop.Access.Token, restored, s_ciphertext, key, 2);
        var fresh = await TrashedAsync(server, laptop, key, Now.AddDays(-2));
        var exactly = await TrashedAsync(server, laptop, key, Now.AddDays(-30));
        var bytes = await StoredBytesAsync(server, laptop.AccountId);

        // Act
        await PurgeAsync(server);

        // Assert
        Assert.Equal(3, StoredFiles(Fixture, laptop.AccountId).Length);
        Assert.Equal(bytes, await StoredBytesAsync(server, laptop.AccountId));
        foreach (var itemId in new[] { restored, fresh, exactly })
        {
            var (status, body, _) = await DownloadAsync(server, laptop.Access.Token, itemId);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Equal(s_ciphertext, body);
        }

        Assert.Empty((await ChangesAsync(server, laptop.Access.Token, 7)).Data.GetProperty("changes").EnumerateArray());
        Assert.Equal(0, Summary().GetProperty("Purged"));
    }

    [FunctionalFact]
    public async Task GivenAContentTheVolumeCannotErase_WhenThePurgeRuns_ThenTheItemStaysTheFailureIsLoggedAndTheNextRunPurgesIt()
    {
        // Arrange
        using var deletions = new PurgeDeletions();
        var server = Start(failingErase: true);
        var laptop = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, laptop.DeviceId);
        var itemId = await TrashedAsync(server, laptop, key, Now.AddDays(-31));
        var bytes = await StoredBytesAsync(server, laptop.AccountId);
        _eraseFails = true;

        // Act
        await PurgeAsync(server);
        var afterFailure = (Files: StoredFiles(Fixture, laptop.AccountId).Length,
            Bytes: await StoredBytesAsync(server, laptop.AccountId), Summary: Summary());
        _eraseFails = false;
        _logs.Clear();
        await PurgeAsync(server);

        // Assert: nothing changed on the failed run (AF-02) ...
        Assert.Equal(1, afterFailure.Files);
        Assert.Equal(bytes, afterFailure.Bytes);
        Assert.Equal(LogLevel.Warning, afterFailure.Summary.Level);
        Assert.Equal(1, afterFailure.Summary.GetProperty("Failed"));
        Assert.Equal(1, deletions.Count("unavailable"));
        // ... and the next run deleted it.
        Assert.Empty(StoredFiles(Fixture, laptop.AccountId));
        Assert.Equal(0, await StoredBytesAsync(server, laptop.AccountId));
        Assert.Equal(HttpStatusCode.NotFound, (await DownloadAsync(server, laptop.Access.Token, itemId)).Status);
        Assert.Equal(1, Summary().GetProperty("Purged"));
        NothingSecretWasLogged(itemId.ToString(), laptop.AccountId.ToString(), "read-only");
    }

    [FunctionalFact]
    public async Task GivenTwoRunsAtOnce_WhenTheyPurgeTheSameItems_ThenEachIsDeletedOnceWithOneTombstone()
    {
        // Arrange: as two instances of the server would, or a run started again while one goes on.
        var server = Start();
        var laptop = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, laptop.DeviceId);
        var items = new List<Guid>();
        for (var index = 0; index < 4; index++)
        {
            items.Add(await TrashedAsync(server, laptop, key, Now.AddDays(-31)));
        }

        // Act
        await Task.WhenAll(PurgeAsync(server), PurgeAsync(server));
        await PurgeAsync(server);

        // Assert
        var summaries = _logs.EntriesOf<TrashPurgeJob>()
            .Where(entry => entry.Message.StartsWith("Purged the Trash", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, summaries.Count);
        Assert.Equal(4, summaries.Sum(entry => (int)entry.GetProperty("Purged")!));
        Assert.All(summaries, entry => Assert.Equal(0, entry.GetProperty("Failed")));
        Assert.Equal(0, summaries[^1].GetProperty("Purged"));
        // Eight uploads took revisions 1 to 8; the four deletions 9 to 12, once each.
        var changes = (await ChangesAsync(server, laptop.Access.Token, 8)).Data.GetProperty("changes").EnumerateArray()
            .Select(change => (change.GetProperty("id").GetGuid(), change.GetProperty("revision").GetInt64())).ToList();
        Assert.Equal(items.Order(), changes.Select(change => change.Item1).Order());
        Assert.Equal([9L, 10L, 11L, 12L], changes.Select(change => change.Item2).Order());
        var account = await QueryDatabaseAsync(server, database =>
            database.Accounts.AsNoTracking().SingleAsync(x => x.PublicId == laptop.AccountId, Token));
        Assert.Equal(13, account.NextRevision);
        Assert.Equal(0, account.StoredBytes);
    }

    [FunctionalFact]
    public async Task GivenDevicesConnectedLive_WhenThePurgeDeletesAnItem_ThenEveryOneOfThemIsToldItsDeletionsNumber()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var laptop = await SignInDeviceAsync(server, identity);
        var phone = await SignInDeviceAsync(server, identity);
        var key = await ContentKeyAsync(server, laptop.DeviceId);
        var itemId = await TrashedAsync(server, laptop, key, Now.AddDays(-31));
        var toldPhone = new List<(Guid, long)>();
        var toldLaptop = new List<(Guid, long)>();
        await using var phoneConnection = Connect(server, phone.Access.Token, toldPhone);
        await using var laptopConnection = Connect(server, laptop.Access.Token, toldLaptop);
        await phoneConnection.StartAsync(Token);
        await laptopConnection.StartAsync(Token);
        await ConnectedAsync(server, laptop.AccountId, 2);

        // Act
        await PurgeAsync(server);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && (Count(toldPhone) < 1 || Count(toldLaptop) < 1))
        {
            await Task.Delay(50, Token);
        }

        // Assert: no device asked for it, so none is left out.
        lock (toldPhone)
        {
            Assert.Equal([(itemId, 3L)], toldPhone);
        }

        lock (toldLaptop)
        {
            Assert.Equal([(itemId, 3L)], toldLaptop);
        }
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

    /// <summary>The storage volume, but for erasing, which fails while <paramref name="failing" /> says so.</summary>
    private sealed class FailingErase(IContentStorage volume, Func<bool> failing) : IContentStorage
    {
        public Task WriteAsync(string key, Stream content, CancellationToken cancellationToken) =>
            volume.WriteAsync(key, content, cancellationToken);

        public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken) =>
            volume.OpenReadAsync(key, cancellationToken);

        public Task<bool> DeleteAsync(string key, CancellationToken cancellationToken) => failing()
            ? throw new IOException("The volume is read-only.")
            : volume.DeleteAsync(key, cancellationToken);

        public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken) =>
            volume.ExistsAsync(key, cancellationToken);

        public Task<int> DeleteAllAsync(string prefix, CancellationToken cancellationToken) =>
            volume.DeleteAllAsync(prefix, cancellationToken);
    }

    /// <summary>The purge's permanent deletions counted by <c>mosaic.sync.deletions</c> while it listens, by outcome.</summary>
    private sealed class PurgeDeletions : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly List<string> _outcomes = [];

        public PurgeDeletions()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == MosaicMetrics.MeterName && instrument.Name == "mosaic.sync.deletions")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            {
                var values = tags.ToArray();

                if (values.Any(tag => tag.Key == "by" && Equals(tag.Value, "purge")))
                {
                    lock (_outcomes)
                    {
                        _outcomes.Add((string)values.Single(tag => tag.Key == "outcome").Value!);
                    }
                }
            });
            _listener.Start();
        }

        public int Count(string outcome)
        {
            lock (_outcomes)
            {
                return _outcomes.Count(each => each == outcome);
            }
        }

        public void Dispose() => _listener.Dispose();
    }
}
