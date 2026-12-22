using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class CreateContentKeyCommandHandlerTests
{
    private static readonly Guid s_keyId = Guid.Parse("3f1c2b4a-5d6e-4f70-8a9b-0c1d2e3f4a5b");

    private readonly SignInTestBed _bed = new();
    private readonly AsyncFakeRepository<VaultEnvelope, long> _envelopes = new();
    private readonly AsyncFakeRepository<ContentKey, long> _contentKeys = new();
    private readonly AsyncFakeRepository<KeyReplacementClaim, long> _claims = new();
    private readonly AsyncFakeRepository<PendingKeyReplacement, long> _pending = new();
    private readonly RecordingUnitOfWork _unitOfWork = new();
    private readonly Mock<ILiveConnections> _live = new();
    private readonly Account _account;
    private readonly Account _otherAccount;

    public CreateContentKeyCommandHandlerTests()
    {
        _account = OpenAccount();
        _otherAccount = OpenAccount();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Account OpenAccount()
    {
        var account = Account.Open(Guid.NewGuid(), SignInTestBed.Now.AddDays(-3));
        _bed.Accounts.CreateAsync(account, TestContext.Current.CancellationToken).GetAwaiter().GetResult();

        return account;
    }

    /// <summary>The account's vault: its two envelopes and its personal key.</summary>
    private async Task StoreVaultAsync(Account account)
    {
        static WrappedVaultKey Read(VaultEnvelopeInput input) => new(Convert.FromBase64String(input.WrappedKey!),
            Convert.FromBase64String(input.Salt!), input.OpsLimit!.Value, input.MemLimit!.Value);

        await _envelopes.CreateRangeAsync(
        [
            VaultEnvelope.Of(account.Id, VaultEnvelopeKind.Passphrase, Read(VaultCommands.Envelope(1)), SignInTestBed.Now),
            VaultEnvelope.Of(account.Id, VaultEnvelopeKind.Recovery, Read(VaultCommands.Envelope(3)), SignInTestBed.Now)
        ], Token);
        await _contentKeys.CreateAsync(ContentKey.Of(account.Id,
            new WrappedContentKey(Guid.NewGuid(), [7, 7, 7], ContentKeyKind.Personal)), Token);
    }

    private CreateContentKeyCommandHandler Handler(IAsyncRepository<ContentKey, long>? contentKeys = null) =>
        new(_bed.Accounts, _envelopes, contentKeys ?? _contentKeys, _bed.Devices, _claims, _pending, _unitOfWork,
            _live.Object, _bed.Clock, _bed.Logger<CreateContentKeyCommandHandler>());

    private async Task<Device> SignInAsync(Account account, DeviceKind kind = DeviceKind.Full)
    {
        var key = new byte[DeviceRegistration.PublicKeyLength];
        var client = kind == DeviceKind.Agent ? DeviceClient.Cli : DeviceClient.App;
        var device = account.SignInDevice(new DeviceRegistration("Laptop", DevicePlatform.Linux, client, kind, key, key),
            new RenewalGrant([1], SignInTestBed.Now.AddDays(30)), SignInTestBed.Now);
        await _bed.Devices.CreateAsync(device, Token);

        return device;
    }

    private async Task ClaimAsync(Device device)
    {
        var claim = new KeyReplacementClaim { Account = device.Account, AccountId = device.AccountId };
        claim.GiveTo(device, SignInTestBed.Now);
        await _claims.CreateAsync(claim, Token);
    }

    /// <summary>A project key of the account, stored, that a removed agent device held: due to be replaced.</summary>
    private async Task<ContentKey> DueKeyAsync(Account account, bool vaultKeyToo = false)
    {
        var key = ContentKey.Of(account.Id,
            new WrappedContentKey(Guid.NewGuid(), Convert.FromBase64String(VaultCommands.Bytes(73, 4)), ContentKeyKind.Project));
        await _contentKeys.CreateAsync(key, Token);
        await _pending.CreateAsync(new PendingKeyReplacement
        {
            Account = account,
            AccountId = account.Id,
            ContentKey = key,
            ContentKeyId = key.Id,
            DueSince = SignInTestBed.Now
        }, Token);

        if (vaultKeyToo)
        {
            await _pending.CreateAsync(new PendingKeyReplacement
            {
                Account = account,
                AccountId = account.Id,
                DueSince = SignInTestBed.Now
            }, Token);
        }

        return key;
    }

    private static CreateContentKeyCommand Successor(Device device, ContentKey replaced, byte fill = 9) =>
        VaultCommands.CreateKey(device.Account.PublicId, s_keyId, fill, command =>
        {
            command.DeviceId = device.PublicId;
            command.Replaces = replaced.PublicId.ToString();
        });

    private static CreateContentKeyCommand Command(Account account, byte fill = 9,
        Action<CreateContentKeyCommand>? change = null) =>
        VaultCommands.CreateKey(account.PublicId, s_keyId, fill, change);

    private List<ContentKey> KeysOf(Account account) => [.. _contentKeys.Query().Where(x => x.AccountId == account.Id)];

    private void NothingSecretWasLogged(CreateContentKeyCommand command) =>
        Assert.All(_bed.Logs.Entries, entry => Assert.False(
            entry.ToString().Contains(command.WrappedKey!, StringComparison.Ordinal),
            "A log entry holds a wrapped key."));

    [UnitFact]
    public async Task GivenAVault_WhenAFullDeviceStoresAProjectsKey_ThenTheAccountHoldsItWrappedAsSent()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var command = Command(_account);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.ContentKeyCreated], output.Messages);
        Assert.True(output.Data!.Created);
        var stored = Assert.Single(KeysOf(_account), x => x.PublicId == s_keyId);
        Assert.Equal(ContentKeyKind.Project, stored.Kind);
        Assert.Equal(Convert.FromBase64String(command.WrappedKey!), stored.WrappedKey);
        Assert.Null(stored.RetiredAt);
        Assert.Equal(2, KeysOf(_account).Count);
        NothingSecretWasLogged(command);
    }

    [UnitFact]
    public async Task GivenAnAgentsKeyDueAndTheClaim_WhenItsSuccessorIsStored_ThenTheOldKeyIsReplacedAndTheDevicesAreTold()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var device = await SignInAsync(_account);
        await ClaimAsync(device);
        var due = await DueKeyAsync(_account);

        // Act
        var output = await Handler().HandleAsync(Successor(device, due), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.True(output.Data!.Created);
        var successor = Assert.Single(KeysOf(_account), x => x.PublicId == s_keyId);
        Assert.Equal(due.Id, successor.ReplacesId);
        Assert.True(successor.IsCurrent);
        Assert.Equal(SignInTestBed.Now, due.ReplacedAt);
        Assert.True(due.IsLive);
        Assert.False(_unitOfWork.RolledBack);
        _live.Verify(x => x.KeysChangedAsync(_account.PublicId, 1, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenASuccessorStoredBefore_WhenItIsSentAgain_ThenItAnswersStoredAndChangesNothing()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var device = await SignInAsync(_account);
        await ClaimAsync(device);
        var due = await DueKeyAsync(_account);
        await Handler().HandleAsync(Successor(device, due), Token);

        // Act
        var output = await Handler().HandleAsync(Successor(device, due), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.False(output.Data!.Created);
        Assert.Single(KeysOf(_account), x => x.PublicId == s_keyId);
    }

    [UnitFact]
    public async Task GivenNoClaim_WhenASuccessorIsStored_ThenItIsRefusedAndNothingChanges()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var device = await SignInAsync(_account);
        var due = await DueKeyAsync(_account);

        // Act
        var output = await Handler().HandleAsync(Successor(device, due), Token);

        // Assert
        Assert.Equal([VaultMessages.KeyReplacementNotClaimed], output.Errors);
        Assert.Null(due.ReplacedAt);
        Assert.DoesNotContain(KeysOf(_account), x => x.PublicId == s_keyId);
    }

    [UnitTheory]
    [InlineData("not-due")]
    [InlineData("replaced")]
    [InlineData("vault-key-due")]
    [InlineData("unknown")]
    public async Task GivenAKeyThatIsNotOneToReplaceAlone_WhenASuccessorIsStored_ThenTheKeyIsNotDue(string which)
    {
        // Arrange
        await StoreVaultAsync(_account);
        var device = await SignInAsync(_account);
        await ClaimAsync(device);
        var key = await DueKeyAsync(_account, vaultKeyToo: which == "vault-key-due");
        switch (which)
        {
            case "not-due":
                await _pending.DeleteAsync(_pending.Query().Single(x => x.ContentKeyId == key.Id), Token);
                break;
            case "replaced":
                key.ReplacedAt = SignInTestBed.Now;
                break;
            case "unknown":
                key = ContentKey.Of(_account.Id, new WrappedContentKey(Guid.NewGuid(), [1], ContentKeyKind.Project));
                break;
        }

        // Act
        var output = await Handler().HandleAsync(Successor(device, key), Token);

        // Assert
        Assert.Equal([VaultMessages.ContentKeyNotDue], output.Errors);
        Assert.DoesNotContain(KeysOf(_account), x => x.PublicId == s_keyId);
    }

    [UnitFact]
    public async Task GivenAnotherDeviceReplacingTheKeys_WhenAProjectsKeyIsStored_ThenItWaitsForTheReplacement()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var replacing = await SignInAsync(_account);
        var device = await SignInAsync(_account);
        await ClaimAsync(replacing);

        // Act
        var output = await Handler().HandleAsync(Command(_account, change: x => x.DeviceId = device.PublicId), Token);

        // Assert
        Assert.Equal([VaultMessages.KeyReplacementHeldElsewhere], output.Errors);
        Assert.DoesNotContain(KeysOf(_account), x => x.PublicId == s_keyId);
    }

    [UnitFact]
    public async Task GivenAVaultKeyReplacedSince_WhenAKeyWrappedByTheOldOneIsStored_ThenTheVersionChanged()
    {
        // Arrange
        await StoreVaultAsync(_account);
        foreach (var envelope in _envelopes.Query())
        {
            envelope.VaultKeyVersion = 2;
        }

        // Act
        var output = await Handler().HandleAsync(Command(_account, change: x => x.VaultKeyVersion = 1), Token);

        // Assert
        Assert.Equal([VaultMessages.VaultKeyVersionChanged], output.Errors);
        Assert.DoesNotContain(KeysOf(_account), x => x.PublicId == s_keyId);
    }

    [UnitFact]
    public async Task GivenTheSameKeyStoredBefore_WhenItIsSentAgain_ThenItAnswersStoredAndKeepsOneCopy()
    {
        // Arrange
        await StoreVaultAsync(_account);
        await Handler().HandleAsync(Command(_account), Token);

        // Act
        var output = await Handler().HandleAsync(Command(_account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.ContentKeyAlreadyStored], output.Messages);
        Assert.False(output.Data!.Created);
        Assert.Single(KeysOf(_account), x => x.PublicId == s_keyId);
    }

    [UnitTheory]
    [InlineData(10, VaultCommands.Project)]
    [InlineData(9, VaultCommands.Personal)]
    public async Task GivenAnotherKeyUnderTheIdentifier_WhenAKeyIsStoredUnderIt_ThenItIsAConflictAndTheOtherStays(
        byte fill, string storedKind)
    {
        // Arrange
        await StoreVaultAsync(_account);
        var kind = Enum.Parse<ContentKeyKind>(storedKind);
        await _contentKeys.CreateAsync(ContentKey.Of(_account.Id,
            new WrappedContentKey(s_keyId, Convert.FromBase64String(VaultCommands.Bytes(73, fill)), kind)), Token);

        // Act
        var output = await Handler().HandleAsync(Command(_account, fill: 9), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.ContentKeyTaken], output.Errors);
        var stored = Assert.Single(KeysOf(_account), x => x.PublicId == s_keyId);
        Assert.Equal(kind, stored.Kind);
        Assert.Equal(Convert.FromBase64String(VaultCommands.Bytes(73, fill)), stored.WrappedKey);
    }

    [UnitFact]
    public async Task GivenAnotherAccountsKeyUnderTheIdentifier_WhenTheAccountStoresItsOwn_ThenBothAreKept()
    {
        // Arrange
        await StoreVaultAsync(_account);
        await StoreVaultAsync(_otherAccount);
        await Handler().HandleAsync(Command(_otherAccount, fill: 4), Token);

        // Act
        var output = await Handler().HandleAsync(Command(_account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Single(KeysOf(_account), x => x.PublicId == s_keyId);
        Assert.Single(KeysOf(_otherAccount), x => x.PublicId == s_keyId);
    }

    [UnitFact]
    public async Task GivenNoVault_WhenAKeyIsStored_ThenItSaysTheAccountHasNoVaultAndStoresNothing()
    {
        // Act
        var output = await Handler().HandleAsync(Command(_account), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.VaultNotFound], output.Errors);
        Assert.Empty(_contentKeys.Query());
    }

    [UnitFact]
    public async Task GivenAnUnknownAccount_WhenAKeyIsStored_ThenTheAccountIsNotFound()
    {
        // Arrange
        var command = VaultCommands.CreateKey(Guid.NewGuid(), s_keyId);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.Equal([AccountMessages.AccountNotFound], output.Errors);
        Assert.Empty(_contentKeys.Query());
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItStoresAKey_ThenItIsRefusedAndNothingIsStored()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var command = Command(_account, change: x => x.DeviceKind = DeviceKind.Agent);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.AgentDeviceCannotCreateKey], output.Errors);
        Assert.DoesNotContain(KeysOf(_account), x => x.PublicId == s_keyId);
    }

    [UnitFact]
    public async Task GivenAKeyThatIsNotOneMosaicMakes_WhenStored_ThenItSaysWhyAndStoresNothing()
    {
        // Arrange
        await StoreVaultAsync(_account);

        // Act
        var invalid = await Handler().HandleAsync(Command(_account, change: x => x.WrappedKey = "not base64!"), Token);
        var personal = await Handler().HandleAsync(
            Command(_account, change: x => x.Kind = VaultCommands.Personal), Token);

        // Assert
        Assert.Equal([VaultMessages.ContentKeyInvalid], invalid.Errors);
        Assert.Equal([VaultMessages.ProjectKeyOnly], personal.Errors);
        Assert.Single(KeysOf(_account));
    }

    [UnitFact]
    public async Task GivenTheSameKeyStoredMeanwhileByAnEarlierTry_WhenTheCreateFailsOnTheIdentifier_ThenItAnswersStored()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var command = Command(_account);
        var racing = new RacingCreates(_contentKeys, ContentKey.Of(_account.Id,
            new WrappedContentKey(s_keyId, Convert.FromBase64String(command.WrappedKey!), ContentKeyKind.Project)));

        // Act
        var output = await Handler(racing).HandleAsync(command, Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.ContentKeyAlreadyStored], output.Messages);
        Assert.Single(KeysOf(_account), x => x.PublicId == s_keyId);
    }

    [UnitFact]
    public async Task GivenAnotherKeyStoredMeanwhile_WhenTheCreateFailsOnTheIdentifier_ThenItIsAConflict()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var racing = new RacingCreates(_contentKeys, ContentKey.Of(_account.Id,
            new WrappedContentKey(s_keyId, [1, 2, 3], ContentKeyKind.Project)));

        // Act
        var output = await Handler(racing).HandleAsync(Command(_account), Token);

        // Assert
        Assert.Equal([VaultMessages.ContentKeyTaken], output.Errors);
    }

    [UnitFact]
    public async Task GivenTheKeyCannotBeStored_WhenStored_ThenItIsUnavailable()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var command = Command(_account);
        var contentKeys = new FailingCreates<ContentKey>(_contentKeys, RelationalErrors.TransientMessage);

        // Act
        var output = await Handler(contentKeys).HandleAsync(command, Token);

        // Assert
        Assert.Equal([VaultMessages.ContentKeyUnavailable], output.Errors);
        Assert.DoesNotContain(KeysOf(_account), x => x.PublicId == s_keyId);
        NothingSecretWasLogged(command);
    }

    /// <summary>
    ///     The fake repository, where another request stores <c>winner</c> just before this one creates its key, which then
    ///     fails on the identifier's index as PostgreSQL's would.
    /// </summary>
    private sealed class RacingCreates(AsyncFakeRepository<ContentKey, long> inner, ContentKey winner)
        : IAsyncRepository<ContentKey, long>
    {
        public async Task<DataOutput<long>> CreateAsync(ContentKey entity, CancellationToken ct = default)
        {
            await inner.CreateAsync(winner, ct);

            return DataOutput<long>.New.WithError(RelationalErrors.UniqueViolationMessage);
        }

        public IQueryable<ContentKey> Query() => inner.Query();

        public Task<DataOutput<IEnumerable<ContentKey>>> GetAllAsync(CancellationToken ct = default) =>
            inner.GetAllAsync(ct);

        public Task<DataOutput<ContentKey?>> GetByIdAsync(long id, CancellationToken ct = default) =>
            inner.GetByIdAsync(id, ct);

        public Task<DataOutput<IEnumerable<long>>> CreateRangeAsync(IEnumerable<ContentKey> entities,
            CancellationToken ct = default) => inner.CreateRangeAsync(entities, ct);

        public Task<DataOutput<ContentKey>> UpdateAsync(ContentKey entity, CancellationToken ct = default) =>
            inner.UpdateAsync(entity, ct);

        public Task<DataOutput<IEnumerable<ContentKey>>> UpdateRangeAsync(IEnumerable<ContentKey> entities,
            CancellationToken ct = default) => inner.UpdateRangeAsync(entities, ct);

        public Task<DataOutput<long>> DeleteAsync(ContentKey entity, CancellationToken ct = default) =>
            inner.DeleteAsync(entity, ct);

        public Task<DataOutput<IEnumerable<long>>> DeleteRangeAsync(IEnumerable<long> ids,
            CancellationToken ct = default) => inner.DeleteRangeAsync(ids, ct);
    }
}
