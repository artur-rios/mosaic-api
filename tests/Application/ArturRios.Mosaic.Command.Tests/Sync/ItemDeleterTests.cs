using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Sync;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Mosaic.Shared.Storage;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Sync;

public class ItemDeleterTests
{
    private static readonly byte[] s_signature = [.. Enumerable.Repeat((byte)3, NewRevision.SignatureLength)];
    private static readonly byte[] s_content = [.. Enumerable.Repeat((byte)42, 120)];

    private readonly SignInTestBed _bed = new();
    private readonly AsyncFakeRepository<Item, long> _items = new();
    private readonly MemoryContentStorage _storage = new();
    private readonly Mock<ILiveConnections> _live = new();
    private readonly Account _account;
    private readonly ContentKey _personal;
    private readonly ContentKey _project;
    private readonly Device _laptop;
    private readonly Device _agent;

    public ItemDeleterTests()
    {
        _account = Account.Open(Guid.NewGuid(), SignInTestBed.Now.AddDays(-40));
        _bed.Accounts.CreateAsync(_account, Token).GetAwaiter().GetResult();
        _personal = Key(ContentKeyKind.Personal, 1);
        _project = Key(ContentKeyKind.Project, 2);
        _laptop = Device(DeviceKind.Full);
        _agent = Device(DeviceKind.Agent, _project);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ContentKey Key(ContentKeyKind kind, long id) =>
        new() { Id = id, PublicId = Guid.NewGuid(), Account = _account, AccountId = _account.Id, Kind = kind, WrappedKey = [1] };

    private Device Device(DeviceKind kind, params ContentKey[] projects)
    {
        var key = Enumerable.Repeat((byte)5, DeviceRegistration.PublicKeyLength).ToArray();
        var client = kind == DeviceKind.Agent ? DeviceClient.Cli : DeviceClient.App;
        var device = _account.SignInDevice(new DeviceRegistration("Laptop", DevicePlatform.Linux, client, kind, key, key),
            new RenewalGrant([7], SignInTestBed.Now.AddDays(30)), SignInTestBed.Now);
        _bed.Devices.CreateAsync(device, Token).GetAwaiter().GetResult();

        foreach (var project in projects)
        {
            device.KeyGrants.Add(new DeviceKeyGrant
            {
                Device = device,
                DeviceId = device.Id,
                Kind = DeviceKeyGrantKind.ContentKey,
                ContentKey = project,
                ContentKeyId = project.Id,
                SealedKey = [2]
            });
        }

        return device;
    }

    /// <summary>An item of <see cref="s_content" />, its content in the storage, in the Trash since <paramref name="trashedAt" />.</summary>
    private Item Stored(DateTimeOffset? trashedAt, ContentKey? key = null)
    {
        var storageKey = $"items/{_account.PublicId:N}/{Guid.NewGuid():N}";
        _storage.Contents[storageKey] = s_content;
        var item = _account.StoreRevision(null,
            new NewRevision(Guid.NewGuid(), null, key ?? _personal, _laptop, s_signature, storageKey, s_content.Length,
                trashedAt), SignInTestBed.Now.AddDays(-35)).Item;
        _items.CreateAsync(item, Token).GetAwaiter().GetResult();

        return item;
    }

    private Item Trashed(ContentKey? key = null) => Stored(SignInTestBed.Now.AddDays(-2), key);

    private ItemDeleter Deleter(IAsyncRepository<Item, long>? items = null, IContentStorage? storage = null) =>
        new(_bed.Accounts, items ?? _items, _bed.Devices, storage ?? _storage, _live.Object, _bed.Clock,
            _bed.Logger<ItemDeleter>());

    private ItemDeletionRequest Request(Item item, Guid? deviceId = null, DateTimeOffset? trashedBefore = null) =>
        new(_account.PublicId, item.PublicId, deviceId ?? _laptop.PublicId, trashedBefore);

    private void NothingWasAnnounced() =>
        _live.Verify(x => x.ItemsChangedAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<ItemChange>(),
            It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);

    private void NothingOfTheItemWasLogged(Item item)
    {
        foreach (var entry in _bed.Logs.Entries)
        {
            var text = entry.ToString();
            Assert.DoesNotContain(item.PublicId.ToString(), text);
            Assert.DoesNotContain(_account.PublicId.ToString(), text);
            Assert.DoesNotContain(_account.PublicId.ToString("N"), text);
        }
    }

    [UnitFact]
    public async Task GivenAnItemInTheTrash_WhenItIsDeleted_ThenItsContentAndRevisionGoAndItStaysAsANumberedTombstone()
    {
        // Arrange
        var kept = Stored(null);
        var item = Trashed();
        var storageKey = item.Revision.StorageKey;

        // Act
        var deletion = await Deleter().DeleteAsync(Request(item), Token);

        // Assert
        Assert.Equal(new ItemDeletion(ItemDeletionOutcome.Deleted, 3), deletion);
        Assert.False(_storage.Contents.ContainsKey(storageKey));
        Assert.True(_storage.Contents.ContainsKey(kept.Revision.StorageKey));
        var tombstone = _items.Query().Single(x => x.PublicId == item.PublicId);
        Assert.Equal(3, tombstone.CurrentRevision);
        Assert.Equal(SignInTestBed.Now, tombstone.DeletedAt);
        Assert.Null(tombstone.Revision);
        Assert.Equal(0, tombstone.Size);
        Assert.Equal(s_content.Length, _account.StoredBytes);
        Assert.Equal(4, _account.NextRevision);
        NothingOfTheItemWasLogged(item);
    }

    [UnitFact]
    public async Task GivenAnItemInTheTrash_WhenADeviceDeletesIt_ThenTheOtherDevicesThatMayReceiveItAreToldItsNewNumber()
    {
        // Arrange
        var item = Trashed(_project);

        // Act
        await Deleter().DeleteAsync(Request(item), Token);

        // Assert
        _live.Verify(x => x.ItemsChangedAsync(_account.PublicId, _laptop.PublicId, new ItemChange(item.PublicId, 2),
            It.Is<IReadOnlyCollection<Guid>>(agents => agents.SequenceEqual(new[] { _agent.PublicId })),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenThePurge_WhenItDeletesAnItemOfThePersonalKey_ThenEveryFullDeviceIsToldAndNoAgent()
    {
        // Arrange
        var item = Stored(SignInTestBed.Now.AddDays(-31));

        // Act
        var deletion = await Deleter().DeleteAsync(
            new ItemDeletionRequest(_account.PublicId, item.PublicId, null, SignInTestBed.Now.AddDays(-30)), Token);

        // Assert
        Assert.Equal(ItemDeletionOutcome.Deleted, deletion.Outcome);
        _live.Verify(x => x.ItemsChangedAsync(_account.PublicId, Guid.Empty, new ItemChange(item.PublicId, 2),
            It.Is<IReadOnlyCollection<Guid>>(agents => agents.Count == 0), It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenAnItemTrashedSinceTheBound_WhenThePurgeAsks_ThenItStays()
    {
        // Arrange
        var item = Trashed();

        // Act
        var deletion = await Deleter().DeleteAsync(Request(item, trashedBefore: SignInTestBed.Now.AddDays(-30)), Token);

        // Assert
        Assert.Equal(new ItemDeletion(ItemDeletionOutcome.NotInTrash, 1), deletion);
        Assert.Null(item.DeletedAt);
        Assert.Single(_storage.Contents);
    }

    [UnitFact]
    public async Task GivenAnItemOutOfTheTrash_WhenItIsDeleted_ThenItIsRefusedWithItsCurrentRevisionAndNothingChanges()
    {
        // Arrange
        var item = Stored(null);

        // Act
        var deletion = await Deleter().DeleteAsync(Request(item), Token);

        // Assert
        Assert.Equal(new ItemDeletion(ItemDeletionOutcome.NotInTrash, 1), deletion);
        Assert.Null(item.DeletedAt);
        Assert.NotNull(item.Revision);
        Assert.Single(_storage.Contents);
        Assert.Equal(s_content.Length, _account.StoredBytes);
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenNoSuchItemOrAnotherAccountsItem_WhenItIsDeleted_ThenItIsNotFound()
    {
        // Arrange
        var item = Trashed();
        var other = Account.Open(Guid.NewGuid(), SignInTestBed.Now);
        await _bed.Accounts.CreateAsync(other, Token);

        // Act
        var unknown = await Deleter().DeleteAsync(new ItemDeletionRequest(_account.PublicId, Guid.NewGuid()), Token);
        var foreign = await Deleter().DeleteAsync(new ItemDeletionRequest(other.PublicId, item.PublicId), Token);
        var noAccount = await Deleter().DeleteAsync(new ItemDeletionRequest(Guid.NewGuid(), item.PublicId), Token);

        // Assert
        Assert.Equal(ItemDeletionOutcome.NotFound, unknown.Outcome);
        Assert.Equal(ItemDeletionOutcome.NotFound, foreign.Outcome);
        Assert.Equal(ItemDeletionOutcome.NotFound, noAccount.Outcome);
        Assert.Null(item.DeletedAt);
        Assert.Single(_storage.Contents);
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenADeletedItem_WhenItIsDeletedAgain_ThenItIsNotFoundAndKeepsItsNumber()
    {
        // Arrange
        var item = Trashed();
        await Deleter().DeleteAsync(Request(item), Token);
        _live.Invocations.Clear();

        // Act
        var again = await Deleter().DeleteAsync(Request(item), Token);

        // Assert
        Assert.Equal(ItemDeletionOutcome.NotFound, again.Outcome);
        Assert.Equal(2, item.CurrentRevision);
        Assert.Equal(3, _account.NextRevision);
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenAContentThatCannotBeErased_WhenTheItemIsDeleted_ThenItIsUnavailableAndNothingChanges()
    {
        // Arrange
        var item = Trashed();
        var storage = new Mock<IContentStorage>();
        storage.Setup(x => x.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("the volume is read-only"));

        // Act
        var deletion = await Deleter(storage: storage.Object).DeleteAsync(Request(item), Token);

        // Assert
        Assert.Equal(ItemDeletionOutcome.Unavailable, deletion.Outcome);
        Assert.Null(item.DeletedAt);
        Assert.NotNull(item.Revision);
        Assert.Equal(2, _account.NextRevision);
        Assert.Equal(s_content.Length, _account.StoredBytes);
        NothingWasAnnounced();
        NothingOfTheItemWasLogged(item);
    }

    [UnitFact]
    public async Task GivenAnotherSaveOfTheAccountFirst_WhenTheDeletionFailsOnConcurrency_ThenItIsReadAgainAndDeleted()
    {
        // Arrange
        var item = Trashed();
        var flaky = new FlakyUpdates<Item>(_items, RelationalErrors.ConcurrencyMessage, 1);

        // Act
        var deletion = await Deleter(flaky).DeleteAsync(Request(item), Token);

        // Assert
        Assert.Equal(new ItemDeletion(ItemDeletionOutcome.Deleted, 2), deletion);
        Assert.Equal(2, flaky.Updates);
        Assert.Equal(3, _account.NextRevision);
        Assert.Equal(0, _account.StoredBytes);
        Assert.NotNull(item.DeletedAt);
    }

    [UnitFact]
    public async Task GivenARestoringSavedFirst_WhenTheDeletionIsReadAgain_ThenTheRestoringWinsAndTheItemStays()
    {
        // Arrange
        var item = Trashed();
        var restoring = new SavedFirst(_items, () =>
        {
            // Another device's restoring, saved while the deletion waited: the item is out of the Trash, revision 2.
            var restoredKey = $"items/{_account.PublicId:N}/restored";
            _storage.Contents[restoredKey] = s_content;
            _account.StoreRevision(item,
                new NewRevision(item.PublicId, item.CurrentRevision, _personal, _laptop, s_signature, restoredKey,
                    s_content.Length, null), SignInTestBed.Now);
        });

        // Act
        var deletion = await Deleter(restoring).DeleteAsync(Request(item), Token);

        // Assert
        Assert.Equal(ItemDeletionOutcome.NotInTrash, deletion.Outcome);
        Assert.Null(item.DeletedAt);
        Assert.Null(item.TrashedAt);
        Assert.True(_storage.Contents.ContainsKey(item.Revision.StorageKey));
        Assert.Equal(s_content.Length, _account.StoredBytes);
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenTheSaveKeepsFailing_WhenTheItemIsDeleted_ThenItIsUnavailableAndTheItemIsAsItWas()
    {
        // Arrange
        var item = Trashed();
        var failing = new FailingUpdates<Item>(_items, RelationalErrors.ConcurrencyMessage);

        // Act
        var deletion = await Deleter(failing).DeleteAsync(Request(item), Token);

        // Assert
        Assert.Equal(ItemDeletionOutcome.Unavailable, deletion.Outcome);
        Assert.Equal(ItemDeleter.SaveAttempts, failing.Updates);
        Assert.Null(item.DeletedAt);
        Assert.NotNull(item.Revision);
        Assert.Equal(1, item.CurrentRevision);
        Assert.Equal(2, _account.NextRevision);
        Assert.Equal(s_content.Length, _account.StoredBytes);
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenASaveFailingForAnotherReason_WhenTheItemIsDeleted_ThenItIsUnavailableAtOnce()
    {
        // Arrange
        var item = Trashed();
        var failing = new FailingUpdates<Item>(_items, RelationalErrors.GenericMessage);

        // Act
        var deletion = await Deleter(failing).DeleteAsync(Request(item), Token);

        // Assert
        Assert.Equal(ItemDeletionOutcome.Unavailable, deletion.Outcome);
        Assert.Equal(1, failing.Updates);
        Assert.Null(item.DeletedAt);
    }

    /// <summary>
    ///     The fake repository, its first update refused as another save of the account came first, which
    ///     <c>savedMeanwhile</c> makes when the item is read again, as the database would answer it then.
    /// </summary>
    private sealed class SavedFirst(AsyncFakeRepository<Item, long> inner, Action savedMeanwhile)
        : IAsyncRepository<Item, long>
    {
        private int _updates;
        private bool _pending;

        public Task<DataOutput<Item>> UpdateAsync(Item entity, CancellationToken ct = default)
        {
            if (++_updates > 1)
            {
                return inner.UpdateAsync(entity, ct);
            }

            _pending = true;

            return Task.FromResult(DataOutput<Item>.New.WithError(RelationalErrors.ConcurrencyMessage));
        }

        public IQueryable<Item> Query()
        {
            if (_pending)
            {
                _pending = false;
                savedMeanwhile();
            }

            return inner.Query();
        }

        public Task<DataOutput<IEnumerable<Item>>> GetAllAsync(CancellationToken ct = default) => inner.GetAllAsync(ct);

        public Task<DataOutput<Item?>> GetByIdAsync(long id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);

        public Task<DataOutput<long>> CreateAsync(Item entity, CancellationToken ct = default) =>
            inner.CreateAsync(entity, ct);

        public Task<DataOutput<IEnumerable<long>>> CreateRangeAsync(IEnumerable<Item> entities,
            CancellationToken ct = default) => inner.CreateRangeAsync(entities, ct);

        public Task<DataOutput<IEnumerable<Item>>> UpdateRangeAsync(IEnumerable<Item> entities,
            CancellationToken ct = default) => inner.UpdateRangeAsync(entities, ct);

        public Task<DataOutput<long>> DeleteAsync(Item entity, CancellationToken ct = default) =>
            inner.DeleteAsync(entity, ct);

        public Task<DataOutput<IEnumerable<long>>> DeleteRangeAsync(IEnumerable<long> ids,
            CancellationToken ct = default) => inner.DeleteRangeAsync(ids, ct);
    }
}
