using System.Text;
using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class UploadItemCommandHandlerTests
{
    private static readonly Guid s_itemId = Guid.Parse("0b6f8c55-4a3e-4f0e-9a51-6f3c2b1d7e90");
    private static readonly string s_signature = Convert.ToBase64String([.. Enumerable.Repeat((byte)3, 64)]);
    private static readonly byte[] s_content = Encoding.UTF8.GetBytes("ciphertext standing in for an encrypted note");

    private readonly SignInTestBed _bed = new();
    private readonly AsyncFakeRepository<Item, long> _items = new();
    private readonly AsyncFakeRepository<ContentKey, long> _keys = new();
    private readonly AsyncFakeRepository<Device, long> _devices = new();
    private readonly AsyncFakeRepository<DeviceKeyGrant, long> _grants = new();
    private readonly MemoryContentStorage _storage = new();
    private readonly Mock<IUploadAllowance> _allowance = new();
    private readonly Mock<ILiveConnections> _live = new();
    private readonly Account _account;
    private readonly ContentKey _personal;
    private readonly ContentKey _project;
    private readonly Device _laptop;

    public UploadItemCommandHandlerTests()
    {
        Allow(new UploadAllowance(true, false, null, null));
        _account = Account.Open(Guid.NewGuid(), SignInTestBed.Now.AddDays(-1));
        _bed.Accounts.CreateAsync(_account, Token).GetAwaiter().GetResult();
        _personal = Key(ContentKeyKind.Personal);
        _project = Key(ContentKeyKind.Project);
        _laptop = Device();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private void Allow(UploadAllowance allowance) =>
        _allowance.Setup(x => x.ForAccountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(allowance);

    private ContentKey Key(ContentKeyKind kind)
    {
        var key = new ContentKey
        {
            PublicId = Guid.NewGuid(),
            Account = _account,
            AccountId = _account.Id,
            Kind = kind,
            WrappedKey = [1]
        };
        _keys.CreateAsync(key, Token).GetAwaiter().GetResult();

        return key;
    }

    private Device Device(DeviceKind kind = DeviceKind.Full, params ContentKey[] projects)
    {
        var key = Enumerable.Repeat((byte)5, DeviceRegistration.PublicKeyLength).ToArray();
        var client = kind == DeviceKind.Agent ? DeviceClient.Cli : DeviceClient.App;
        var device = _account.SignInDevice(new DeviceRegistration("Laptop", DevicePlatform.Linux, client, kind, key, key),
            new RenewalGrant([7], SignInTestBed.Now.AddDays(30)), SignInTestBed.Now);
        _devices.CreateAsync(device, Token).GetAwaiter().GetResult();

        foreach (var project in projects)
        {
            var grant = new DeviceKeyGrant
            {
                Device = device,
                DeviceId = device.Id,
                Kind = DeviceKeyGrantKind.ContentKey,
                ContentKey = project,
                ContentKeyId = project.Id,
                SealedKey = [2]
            };
            device.KeyGrants.Add(grant);
            _grants.CreateAsync(grant, Token).GetAwaiter().GetResult();
        }

        return device;
    }

    private UploadItemCommandHandler Handler(IAsyncRepository<Item, long>? items = null) =>
        new(_bed.Accounts, items ?? _items, _keys, _devices, _grants, _storage, _allowance.Object, _live.Object,
            _bed.Clock, _bed.Logger<UploadItemCommandHandler>());

    private UploadItemCommand Command(Device? device = null, long? baseRevision = null, ContentKey? key = null,
        byte[]? content = null, long? contentLength = -1, DateTimeOffset? trashedAt = null) => new()
        {
            AccountId = _account.PublicId,
            DeviceId = (device ?? _laptop).PublicId,
            DeviceKind = (device ?? _laptop).Kind,
            ItemId = s_itemId,
            BaseRevision = baseRevision,
            ContentKeyId = (key ?? _personal).PublicId,
            Signature = s_signature,
            TrashedAt = trashedAt,
            Content = new MemoryStream(content ?? s_content),
            ContentLength = contentLength == -1 ? (content ?? s_content).Length : contentLength
        };

    private async Task<long> StoredAsync(byte[]? content = null, ContentKey? key = null, long? baseRevision = null)
    {
        var output = await Handler().HandleAsync(Command(content: content, key: key, baseRevision: baseRevision), Token);
        Assert.True(output.Success, string.Join("; ", output.Errors));

        return output.Data!.Revision!.Value;
    }

    private Item StoredItem() => _items.Query().Single(x => x.PublicId == s_itemId);

    private static void Refused(DataOutput<UploadItemCommandOutput?> output, string error)
    {
        Assert.False(output.Success);
        Assert.Equal([error], output.Errors);
    }

    private void NothingWasAnnounced() =>
        _live.Verify(x => x.ItemsChangedAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<ItemChange>(),
            It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);

    private void NothingSecretWasLogged()
    {
        foreach (var entry in _bed.Logs.Entries)
        {
            var text = entry.ToString();
            Assert.DoesNotContain(s_signature, text);
            Assert.DoesNotContain("ciphertext", text);
            Assert.DoesNotContain(s_itemId.ToString(), text);
            Assert.DoesNotContain(_account.PublicId.ToString(), text);
        }
    }

    [UnitFact]
    public async Task GivenANewItem_WhenUploaded_ThenItIsStoredAsRevisionOneAndAnnouncedToTheOtherDevices()
    {
        // Act
        var output = await Handler().HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([ItemMessages.RevisionStored], output.Messages);
        Assert.Equal(s_itemId, output.Data!.Id);
        Assert.Equal(1, output.Data.Revision);
        Assert.Equal(s_content.Length, output.Data.Size);
        var item = StoredItem();
        Assert.Equal(1, item.CurrentRevision);
        Assert.Same(_personal, item.ContentKey);
        Assert.Same(_laptop, item.Revision.Device);
        Assert.Equal(Convert.FromBase64String(s_signature), item.Revision.Signature);
        Assert.Equal(s_content, _storage.Contents[item.Revision.StorageKey]);
        Assert.StartsWith($"items/{_account.PublicId:N}/", item.Revision.StorageKey);
        Assert.Equal(2, _account.NextRevision);
        Assert.Equal(s_content.Length, _account.StoredBytes);
        _live.Verify(x => x.ItemsChangedAsync(_account.PublicId, _laptop.PublicId, new ItemChange(s_itemId, 1),
            It.Is<IReadOnlyCollection<Guid>>(agents => agents.Count == 0), It.IsAny<CancellationToken>()), Times.Once);
        NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAnItem_WhenARevisionOnItsCurrentOneIsUploaded_ThenItReplacesItAndThePreviousContentGoes()
    {
        // Arrange
        await StoredAsync();
        var previousKey = StoredItem().Revision.StorageKey;
        byte[] changed = [1, 2, 3, 4];

        // Act
        var output = await Handler().HandleAsync(Command(baseRevision: 1, content: changed), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal(2, output.Data!.Revision);
        var item = StoredItem();
        Assert.Equal(1, item.Revision.BaseRevision);
        Assert.Equal(changed, _storage.Contents[item.Revision.StorageKey]);
        Assert.False(_storage.Contents.ContainsKey(previousKey));
        Assert.Single(_storage.Contents);
        Assert.Equal(changed.Length, _account.StoredBytes);
    }

    [UnitFact]
    public async Task GivenAStaleBaseRevision_WhenUploadingAnItem_ThenReturnsConflictWithTheCurrentRevision()
    {
        // Arrange
        await StoredAsync();
        await StoredAsync(baseRevision: 1);
        _live.Invocations.Clear();

        // Act
        var output = await Handler().HandleAsync(Command(baseRevision: 1, content: [9]), Token);

        // Assert
        Refused(output, ItemMessages.RevisionStale);
        Assert.Equal(2, output.Data!.CurrentRevision);
        Assert.Equal(2, StoredItem().CurrentRevision);
        Assert.Single(_storage.Contents);
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenAnItemThatExists_WhenUploadedAgainAsNew_ThenItIsAConflictWithItsCurrentRevision()
    {
        // Arrange
        await StoredAsync();

        // Act
        var output = await Handler().HandleAsync(Command(), Token);

        // Assert
        Refused(output, ItemMessages.RevisionStale);
        Assert.Equal(1, output.Data!.CurrentRevision);
    }

    [UnitFact]
    public async Task GivenNoSuchItem_WhenUploadedOnABaseRevision_ThenItIsAConflictWithNoCurrentRevision()
    {
        // Act
        var output = await Handler().HandleAsync(Command(baseRevision: 4), Token);

        // Assert
        Refused(output, ItemMessages.RevisionStale);
        Assert.Null(output.Data!.CurrentRevision);
        Assert.Empty(_storage.Contents);
    }

    [UnitFact]
    public async Task GivenAnAnnouncedLengthOverTheItemLimit_WhenUploading_ThenItIs413BeforeTheContentIsRead()
    {
        // Arrange
        Allow(new UploadAllowance(true, false, 10, null));
        var command = Command(content: new byte[11]);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Refused(output, ItemMessages.ItemTooLarge);
        Assert.Equal(11, output.Data!.Size);
        Assert.Equal(10, output.Data.ItemBytes);
        Assert.Equal(0, command.Content!.Position);
        Assert.Empty(_storage.Contents);
    }

    [UnitFact]
    public async Task GivenAContentOverTheItemLimitWithoutALength_WhenUploading_ThenItIs413AndNothingIsKept()
    {
        // Arrange
        Allow(new UploadAllowance(true, false, 10, null));

        // Act
        var output = await Handler().HandleAsync(Command(content: new byte[11], contentLength: null), Token);

        // Assert
        Refused(output, ItemMessages.ItemTooLarge);
        Assert.Equal(10, output.Data!.ItemBytes);
        Assert.Empty(_storage.Contents);
        Assert.Empty(_items.Query());
    }

    [UnitFact]
    public async Task GivenAContentOfExactlyTheItemLimit_WhenUploading_ThenItIsStored()
    {
        // Arrange
        Allow(new UploadAllowance(true, false, 10, null));

        // Act
        var output = await Handler().HandleAsync(Command(content: new byte[10], contentLength: null), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
    }

    [UnitFact]
    public async Task GivenAnUploadPastTheQuota_WhenUploading_ThenItIs413WithTheUseAndTheQuotaAndNothingIsKept()
    {
        // Arrange
        Allow(new UploadAllowance(true, true, null, s_content.Length + 2L));
        await StoredAsync(content: [1, 2, 3], key: _personal);
        var other = Command(content: s_content);
        other.ItemId = Guid.NewGuid();

        // Act
        var output = await Handler().HandleAsync(other, Token);

        // Assert
        Refused(output, ItemMessages.QuotaExceeded);
        Assert.Equal(3, output.Data!.StoredBytes);
        Assert.Equal(s_content.Length + 2L, output.Data.QuotaBytes);
        Assert.True(output.Data.PaymentsEnabled);
        Assert.Single(_storage.Contents);
        Assert.Equal(3, _account.StoredBytes);
    }

    [UnitFact]
    public async Task GivenAnUploadThatFillsTheQuotaExactly_WhenUploading_ThenItIsStored()
    {
        // Arrange
        Allow(new UploadAllowance(true, false, null, s_content.Length));

        // Act
        var output = await Handler().HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
    }

    [UnitFact]
    public async Task GivenAnAccountWithoutAnActiveSubscription_WhenUploading_ThenItIsRefusedAsPaymentRequired()
    {
        // Arrange
        Allow(new UploadAllowance(false, true, null, null));

        // Act
        var output = await Handler().HandleAsync(Command(), Token);

        // Assert
        Refused(output, ItemMessages.SubscriptionRequired);
        Assert.True(output.Data!.PaymentsEnabled);
        Assert.Empty(_storage.Contents);
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenASubscriptionSuspendedForAPaymentOverdue_WhenUploading_ThenItIsRefusedAsPaymentOverdue()
    {
        // Arrange
        Allow(new UploadAllowance(false, true, null, null, PaymentOverdue: true));

        // Act
        var output = await Handler().HandleAsync(Command(), Token);

        // Assert
        Refused(output, ItemMessages.PaymentOverdue);
        Assert.True(output.Data!.PaymentsEnabled);
        Assert.Empty(_storage.Contents);
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenAContentKeyTheVaultDoesNotHaveOrRetired_WhenUploading_ThenItIsRefused()
    {
        // Arrange
        var retired = Key(ContentKeyKind.Project);
        retired.RetiredAt = SignInTestBed.Now;
        var unknown = Command();
        unknown.ContentKeyId = Guid.NewGuid();

        // Act
        var forUnknown = await Handler().HandleAsync(unknown, Token);
        var forRetired = await Handler().HandleAsync(Command(key: retired), Token);

        // Assert
        Refused(forUnknown, ItemMessages.ContentKeyUnknown);
        Refused(forRetired, ItemMessages.ContentKeyUnknown);
        Assert.Empty(_storage.Contents);
    }

    [UnitFact]
    public async Task GivenAKeyAReplacementGaveASuccessor_WhenUploadingWithTheOldKey_ThenItIsRefusedAsUnknown()
    {
        // Arrange: the device re-encrypts with the successor (UC-59), so the old key can be retired.
        var replaced = Key(ContentKeyKind.Project);
        replaced.ReplacedAt = SignInTestBed.Now;

        // Act
        var output = await Handler().HandleAsync(Command(key: replaced), Token);

        // Assert
        Refused(output, ItemMessages.ContentKeyUnknown);
        Assert.Empty(_storage.Contents);
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItUploadsAnItemOfItsProject_ThenItIsStoredAndAgentsHoldingTheKeyAreTold()
    {
        // Arrange
        var agent = Device(DeviceKind.Agent, _project);
        var otherAgent = Device(DeviceKind.Agent, _project);
        Device(DeviceKind.Agent, _personal);

        // Act
        var output = await Handler().HandleAsync(Command(agent, key: _project), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        _live.Verify(x => x.ItemsChangedAsync(_account.PublicId, agent.PublicId, new ItemChange(s_itemId, 1),
            It.Is<IReadOnlyCollection<Guid>>(agents => agents.SequenceEqual(new[] { otherAgent.PublicId })),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItUploadsOutsideItsProjects_ThenItIs403AndNothingIsKept()
    {
        // Arrange
        var agent = Device(DeviceKind.Agent, _project);

        // Act
        var output = await Handler().HandleAsync(Command(agent, key: _personal), Token);

        // Assert
        Refused(output, ItemMessages.AgentDeviceOutsideProjects);
        Assert.Empty(_storage.Contents);
        Assert.Empty(_items.Query());
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItTrashesAnItemOfItsProject_ThenItIs403AsADeletion()
    {
        // Arrange
        await StoredAsync(key: _project);
        var agent = Device(DeviceKind.Agent, _project);

        // Act
        var output = await Handler().HandleAsync(
            Command(agent, baseRevision: 1, key: _project, trashedAt: SignInTestBed.Now), Token);

        // Assert
        Refused(output, ItemMessages.AgentDeviceCannotDelete);
        Assert.Null(StoredItem().TrashedAt);
        Assert.Single(_storage.Contents);
    }

    [UnitTheory]
    [InlineData(2L)]
    [InlineData(3L)]
    [InlineData(null)]
    public async Task GivenAnItemDeletedPermanently_WhenARevisionIsUploadedOverIt_ThenItIsGoneAndNothingIsStored(
        long? baseRevision)
    {
        // Arrange
        await StoredAsync();
        await StoredAsync(baseRevision: 1);
        var item = StoredItem();
        item.TrashedAt = SignInTestBed.Now;
        _account.DeleteItem(item, SignInTestBed.Now);
        _storage.Contents.Clear();
        _live.Invocations.Clear();

        // Act
        var output = await Handler().HandleAsync(Command(baseRevision: baseRevision), Token);

        // Assert
        Refused(output, ItemMessages.ItemDeleted);
        Assert.Equal(s_itemId, output.Data!.Id);
        Assert.Empty(_storage.Contents);
        Assert.NotNull(StoredItem().DeletedAt);
        Assert.Equal(3, StoredItem().CurrentRevision);
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenAFullDevice_WhenItTrashesAnItem_ThenTheTrashTimeIsStored()
    {
        // Arrange
        await StoredAsync();

        // Act
        var output = await Handler().HandleAsync(Command(baseRevision: 1, trashedAt: SignInTestBed.Now), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal(SignInTestBed.Now, StoredItem().TrashedAt);
    }

    [UnitTheory]
    [InlineData("", ItemMessages.SignatureInvalid)]
    [InlineData("AAAA", ItemMessages.SignatureInvalid)]
    [InlineData("not base64!", ItemMessages.SignatureInvalid)]
    public async Task GivenAMalformedSignature_WhenUploading_ThenItIsRefusedAsInvalid(string signature, string error)
    {
        // Arrange
        var command = Command();
        command.Signature = signature;

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Refused(output, error);
        Assert.Empty(_storage.Contents);
    }

    [UnitFact]
    public async Task GivenAZeroBaseAndNoItemOrKey_WhenUploading_ThenEachIsNamed()
    {
        // Arrange
        var command = Command(baseRevision: 0);
        command.ItemId = Guid.Empty;
        command.ContentKeyId = Guid.Empty;
        command.Content = null;

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal(
            [ItemMessages.ItemIdRequired, ItemMessages.ContentKeyRequired, ItemMessages.BaseRevisionInvalid,
                ItemMessages.ContentRequired], output.Errors);
    }

    [UnitFact]
    public async Task GivenAnAccountThatNoLongerExists_WhenUploading_ThenItIsNotFound()
    {
        // Arrange
        var command = Command();
        command.AccountId = Guid.NewGuid();

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Refused(output, AccountMessages.AccountNotFound);
    }

    [UnitFact]
    public async Task GivenAnotherDeviceSavingFirst_WhenTheSaveFailsOnConcurrency_ThenItIsReadAgainAndStoredAfterIt()
    {
        // Arrange
        var flaky = new FlakySaves<Item>(_items, RelationalErrors.ConcurrencyMessage, 1);

        // Act
        var output = await Handler(flaky).HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal(2, flaky.Saves);
        Assert.Single(_storage.Contents);
    }

    [UnitFact]
    public async Task GivenAnotherDeviceStoringTheSameItemFirst_WhenTheSaveFails_ThenItIsAConflictAndNothingIsKept()
    {
        // Arrange
        var flaky = new FlakySaves<Item>(_items, RelationalErrors.UniqueViolationMessage, 1, () =>
        {
            var other = new Item
            {
                PublicId = s_itemId,
                Account = _account,
                AccountId = _account.Id,
                ContentKey = _personal,
                CurrentRevision = 7,
                Revision = new Revision { Number = 7, StorageKey = "items/other" }
            };
            _items.CreateAsync(other, Token).GetAwaiter().GetResult();
        });

        // Act
        var output = await Handler(flaky).HandleAsync(Command(), Token);

        // Assert
        Refused(output, ItemMessages.RevisionStale);
        Assert.Equal(7, output.Data!.CurrentRevision);
        Assert.Empty(_storage.Contents);
    }

    [UnitFact]
    public async Task GivenASaveThatKeepsFailing_WhenUploading_ThenItIsUnavailableAndNothingIsKept()
    {
        // Arrange
        var failing = new FlakySaves<Item>(_items, RelationalErrors.GenericMessage, int.MaxValue);

        // Act
        var output = await Handler(failing).HandleAsync(Command(), Token);

        // Assert
        Refused(output, ItemMessages.UploadUnavailable);
        Assert.Empty(_storage.Contents);
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenConcurrentWritesThatNeverStop_WhenUploading_ThenItGivesUpAsUnavailable()
    {
        // Arrange
        var failing = new FlakySaves<Item>(_items, RelationalErrors.ConcurrencyMessage, int.MaxValue);

        // Act
        var output = await Handler(failing).HandleAsync(Command(), Token);

        // Assert
        Refused(output, ItemMessages.UploadUnavailable);
        Assert.Equal(UploadItemCommandHandler.SaveAttempts, failing.Saves);
        Assert.Empty(_storage.Contents);
    }

    /// <summary>The fake repository, with its first creates and updates refused with <c>error</c> after <c>onFailure</c> ran.</summary>
    private sealed class FlakySaves<T>(AsyncFakeRepository<T, long> inner, string error, int failures, Action? onFailure = null)
        : IAsyncRepository<T, long> where T : Entity<long>
    {
        public int Saves { get; private set; }

        public Task<DataOutput<long>> CreateAsync(T entity, CancellationToken ct = default) =>
            Save(() => inner.CreateAsync(entity, ct), () => DataOutput<long>.New.WithError(error));

        public Task<DataOutput<T>> UpdateAsync(T entity, CancellationToken ct = default) =>
            Save(() => inner.UpdateAsync(entity, ct), () => DataOutput<T>.New.WithError(error));

        private async Task<TOutput> Save<TOutput>(Func<Task<TOutput>> save, Func<TOutput> fail)
        {
            Saves++;

            if (Saves > failures)
            {
                return await save();
            }

            onFailure?.Invoke();

            return fail();
        }

        public IQueryable<T> Query() => inner.Query();

        public Task<DataOutput<IEnumerable<T>>> GetAllAsync(CancellationToken ct = default) => inner.GetAllAsync(ct);

        public Task<DataOutput<T?>> GetByIdAsync(long id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);

        public Task<DataOutput<IEnumerable<long>>> CreateRangeAsync(IEnumerable<T> entities,
            CancellationToken ct = default) => inner.CreateRangeAsync(entities, ct);

        public Task<DataOutput<IEnumerable<T>>> UpdateRangeAsync(IEnumerable<T> entities,
            CancellationToken ct = default) => inner.UpdateRangeAsync(entities, ct);

        public Task<DataOutput<long>> DeleteAsync(T entity, CancellationToken ct = default) =>
            inner.DeleteAsync(entity, ct);

        public Task<DataOutput<IEnumerable<long>>> DeleteRangeAsync(IEnumerable<long> ids,
            CancellationToken ct = default) => inner.DeleteRangeAsync(ids, ct);
    }
}
