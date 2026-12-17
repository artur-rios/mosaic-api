using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class CreateVaultCommandHandlerTests
{
    private readonly SignInTestBed _bed = new();
    private readonly AsyncFakeRepository<VaultEnvelope, long> _envelopes = new();
    private readonly AsyncFakeRepository<ContentKey, long> _contentKeys = new();
    private readonly AsyncFakeRepository<FormerDevice, long> _formerDevices = new();
    private readonly RecordingUnitOfWork _unitOfWork = new();
    private readonly Mock<IUploadAllowance> _allowance = new();
    private readonly Account _account;
    private readonly Account _otherAccount;

    public CreateVaultCommandHandlerTests()
    {
        _account = OpenAccount();
        _otherAccount = OpenAccount();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Account OpenAccount()
    {
        var account = Account.Open(Guid.NewGuid(), SignInTestBed.Now.AddDays(-1));
        _bed.Accounts.CreateAsync(account, TestContext.Current.CancellationToken).GetAwaiter().GetResult();

        return account;
    }

    private CreateVaultCommandHandler Handler(IAsyncRepository<VaultEnvelope, long>? envelopes = null,
        IAsyncRepository<ContentKey, long>? contentKeys = null) =>
        new(_bed.Accounts, envelopes ?? _envelopes, contentKeys ?? _contentKeys, _formerDevices, _unitOfWork,
            _allowance.Object, _bed.Clock, _bed.Logger<CreateVaultCommandHandler>());

    private void SubscriptionIs(bool active) =>
        _allowance.Setup(x => x.ForAccountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UploadAllowance(active, true, null, null));

    private static CreateVaultCommand Command(Account account, Action<CreateVaultCommand>? change = null) =>
        VaultCommands.Create(account.PublicId, change);

    private void NothingSecretWasLogged(CreateVaultCommand command)
    {
        var secrets = new[]
            {
                command.PassphraseEnvelope?.WrappedKey, command.PassphraseEnvelope?.Salt, command.RecoveryEnvelope?.WrappedKey,
                command.RecoveryEnvelope?.Salt
            }
            .Concat(command.ContentKeys?.Select(key => key.WrappedKey) ?? [])
            .OfType<string>()
            .ToList();

        Assert.All(_bed.Logs.Entries, entry => Assert.All(secrets,
            secret => Assert.False(entry.ToString().Contains(secret, StringComparison.Ordinal),
                "A log entry holds a wrapped key or a salt.")));
    }

    [UnitFact]
    public async Task GivenAnAccountWithoutAVault_WhenAFullDeviceCreatesIt_ThenBothEnvelopesAndTheContentKeysAreStoredAsSent()
    {
        // Arrange
        var projectKey = Guid.NewGuid();
        var command = Command(_account, x => x.ContentKeys = [VaultCommands.ContentKey(), VaultCommands.ProjectKey(projectKey)]);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.VaultCreated], output.Messages);
        Assert.True(output.Data!.Created);
        Assert.Equal(2, output.Data.ContentKeys);
        Assert.Equal(1, _unitOfWork.Transactions);
        Assert.False(_unitOfWork.RolledBack);

        var envelopes = _envelopes.Query().OrderBy(x => x.Kind).ToList();
        Assert.Equal([VaultEnvelopeKind.Passphrase, VaultEnvelopeKind.Recovery], envelopes.Select(x => x.Kind));
        Assert.All(envelopes, envelope =>
        {
            Assert.Equal(_account.Id, envelope.AccountId);
            Assert.Equal(VaultCommands.OpsLimit, envelope.OpsLimit);
            Assert.Equal(VaultCommands.MemLimit, envelope.MemLimit);
            Assert.Equal(SignInTestBed.Now, envelope.UpdatedAt);
        });
        Assert.Equal(Convert.FromBase64String(command.PassphraseEnvelope!.WrappedKey!), envelopes[0].WrappedKey);
        Assert.Equal(Convert.FromBase64String(command.PassphraseEnvelope.Salt!), envelopes[0].Salt);
        Assert.Equal(Convert.FromBase64String(command.RecoveryEnvelope!.WrappedKey!), envelopes[1].WrappedKey);
        Assert.Equal(Convert.FromBase64String(command.RecoveryEnvelope.Salt!), envelopes[1].Salt);

        var keys = _contentKeys.Query().ToList();
        Assert.Equal([VaultCommands.PersonalKey, projectKey], keys.Select(x => x.PublicId));
        Assert.Equal([ContentKeyKind.Personal, ContentKeyKind.Project], keys.Select(x => x.Kind));
        Assert.All(keys, key => Assert.Equal(_account.Id, key.AccountId));
        Assert.All(keys, key => Assert.Null(key.RetiredAt));
        Assert.Equal(Convert.FromBase64String(command.ContentKeys![1].WrappedKey!), keys[1].WrappedKey);
        NothingSecretWasLogged(command);
    }

    [UnitFact]
    public async Task GivenAnAccountThatHasAVault_WhenADeviceCreatesOneAgain_ThenItIsAConflictAndNothingIsStored()
    {
        // Arrange
        await Handler().HandleAsync(Command(_account), Token);

        // Act
        var output = await Handler().HandleAsync(Command(_account, x => x.ContentKeys = [VaultCommands.ContentKey(Guid.NewGuid())]), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.VaultExists], output.Errors);
        Assert.Equal(2, _envelopes.Query().Count());
        Assert.Equal([VaultCommands.PersonalKey], _contentKeys.Query().Select(x => x.PublicId));
        Assert.Equal(1, _unitOfWork.Transactions);
    }

    [UnitFact]
    public async Task GivenAnotherAccountsVault_WhenThisAccountCreatesItsOwn_ThenEachAccountHasItsOwnKeys()
    {
        // Arrange
        await Handler().HandleAsync(Command(_otherAccount), Token);

        // Act
        var output = await Handler().HandleAsync(Command(_account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal(2, _envelopes.Query().Count(x => x.AccountId == _account.Id));
        Assert.Equal(2, _envelopes.Query().Count(x => x.AccountId == _otherAccount.Id));
        Assert.Single(_contentKeys.Query(), x => x.AccountId == _account.Id);
        Assert.Single(_contentKeys.Query(), x => x.AccountId == _otherAccount.Id);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItCreatesTheVault_ThenItIsRefusedBeforeAnythingIsRead()
    {
        // Arrange
        var command = Command(_account, x => x.DeviceKind = DeviceKind.Agent);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.AgentDeviceCannotCreate], output.Errors);
        Assert.Empty(_envelopes.Query());
        Assert.Empty(_contentKeys.Query());
        Assert.Equal(0, _unitOfWork.Transactions);
    }

    [UnitFact]
    public async Task GivenKeysThatAreNotOnesMosaicMakes_WhenTheVaultIsCreated_ThenEachProblemIsSaidOnceAndNothingIsStored()
    {
        // Arrange
        var command = Command(_account, x =>
        {
            x.PassphraseEnvelope!.Salt = null;
            x.RecoveryEnvelope!.OpsLimit = 0;
            x.ContentKeys = [];
        });

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.Equal([VaultMessages.EnvelopeInvalid, VaultMessages.ContentKeysRequired], output.Errors);
        Assert.Empty(_envelopes.Query());
        Assert.Equal(0, _unitOfWork.Transactions);
    }

    [UnitFact]
    public async Task GivenAnAccountThatNoLongerExists_WhenItsDeviceCreatesTheVault_ThenItIsNotFound()
    {
        // Act
        var output = await Handler().HandleAsync(VaultCommands.Create(Guid.NewGuid()), Token);

        // Assert
        Assert.Equal([AccountMessages.AccountNotFound], output.Errors);
        Assert.Empty(_envelopes.Query());
    }

    [UnitFact]
    public async Task GivenAnotherDeviceStoredTheVaultMeanwhile_WhenTheEnvelopesFailAsDuplicates_ThenItIsAConflictAndRolledBack()
    {
        // Arrange
        var envelopes = new FailingCreates<VaultEnvelope>(_envelopes, RelationalErrors.UniqueViolationMessage);

        // Act
        var output = await Handler(envelopes).HandleAsync(Command(_account), Token);

        // Assert
        Assert.Equal([VaultMessages.VaultExists], output.Errors);
        Assert.True(_unitOfWork.RolledBack);
        Assert.Empty(_contentKeys.Query());
    }

    [UnitFact]
    public async Task GivenTheContentKeysCannotBeStored_WhenTheVaultIsCreated_ThenItIsUnavailableAndRolledBack()
    {
        // Arrange
        var contentKeys = new FailingCreates<ContentKey>(_contentKeys, RelationalErrors.TransientMessage);

        // Act
        var output = await Handler(contentKeys: contentKeys).HandleAsync(Command(_account), Token);

        // Assert
        Assert.Equal([VaultMessages.VaultUnavailable], output.Errors);
        Assert.True(_unitOfWork.RolledBack);
    }

    [UnitFact]
    public async Task GivenAContentKeyThatDuplicatesOneOfTheAccounts_WhenTheVaultIsCreated_ThenItIsAConflict()
    {
        // Arrange
        var contentKeys = new FailingCreates<ContentKey>(_contentKeys, RelationalErrors.UniqueViolationMessage);

        // Act
        var output = await Handler(contentKeys: contentKeys).HandleAsync(Command(_account), Token);

        // Assert
        Assert.Equal([VaultMessages.VaultExists], output.Errors);
        Assert.True(_unitOfWork.RolledBack);
    }

    [UnitFact]
    public async Task GivenAVaultMovedHere_WhenItIsCreatedWithThePreviousRemotesDevices_ThenTheyAreStoredAsFormerDevices()
    {
        // Arrange
        var laptop = Guid.NewGuid();
        var removed = Guid.NewGuid();
        var command = Command(_account, x => x.FormerDevices =
        [
            VaultCommands.FormerDevice(laptop, "Laptop", fill: 21),
            VaultCommands.FormerDevice(removed, null, "Agent", 22)
        ]);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        var former = _formerDevices.Query().OrderBy(x => x.Name == null).ToList();
        Assert.Equal([laptop, removed], former.Select(x => x.PublicId));
        Assert.Equal(["Laptop", null], former.Select(x => x.Name));
        Assert.Equal([DeviceKind.Full, DeviceKind.Agent], former.Select(x => x.Kind));
        Assert.Equal(Convert.FromBase64String(VaultCommands.Bytes(32, 22)), former[1].SigningPublicKey);
        Assert.All(former, x => Assert.Equal(_account.Id, x.AccountId));
        Assert.Equal(1, _unitOfWork.Transactions);
    }

    [UnitFact]
    public async Task GivenAFormerDeviceThatIsADeviceOfThisAccount_WhenTheVaultIsCreated_ThenItIsRefusedAndNothingIsStored()
    {
        // Arrange
        var device = new Device { Id = 40, PublicId = Guid.NewGuid(), Account = _account, AccountId = _account.Id };
        _account.Devices.Add(device);
        var command = Command(_account, x => x.FormerDevices = [VaultCommands.FormerDevice(device.PublicId)]);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.Equal([VaultMessages.FormerDeviceIsListed], output.Errors);
        Assert.Empty(_envelopes.Query());
        Assert.Empty(_formerDevices.Query());
        Assert.Equal(0, _unitOfWork.Transactions);
    }

    [UnitFact]
    public async Task GivenAVaultTheServerDeleted_WhenADeviceUploadsItAgainWithASubscription_ThenItIsStoredAtItsKeyVersionAndNoLongerDeleted()
    {
        // Arrange
        _account.VaultDeletedAt = SignInTestBed.Now.AddDays(-3);
        SubscriptionIs(active: true);
        var command = Command(_account, x => x.VaultKeyVersion = 3);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.VaultCreated], output.Messages);
        Assert.Null(_account.VaultDeletedAt);
        Assert.All(_envelopes.Query().ToList(), envelope => Assert.Equal(3, envelope.VaultKeyVersion));
        Assert.False(_unitOfWork.RolledBack);
    }

    [UnitFact]
    public async Task GivenAVaultTheServerDeleted_WhenADeviceUploadsItAgainWithoutASubscription_ThenItIsRefusedAndStaysDeleted()
    {
        // Arrange
        var deletedAt = SignInTestBed.Now.AddDays(-3);
        _account.VaultDeletedAt = deletedAt;
        SubscriptionIs(active: false);

        // Act
        var output = await Handler().HandleAsync(Command(_account, x => x.VaultKeyVersion = 1), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.SubscriptionRequiredToUpload], output.Errors);
        Assert.Equal(deletedAt, _account.VaultDeletedAt);
        Assert.Empty(_envelopes.Query());
    }

    [UnitFact]
    public async Task GivenAVaultTheServerDeleted_WhenADeviceUploadsItAgainWithAPaymentOverdue_ThenItIsRefusedAsPaymentOverdue()
    {
        // Arrange
        var deletedAt = SignInTestBed.Now.AddDays(-3);
        _account.VaultDeletedAt = deletedAt;
        _allowance.Setup(x => x.ForAccountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UploadAllowance(false, true, null, null, PaymentOverdue: true));

        // Act
        var output = await Handler().HandleAsync(Command(_account, x => x.VaultKeyVersion = 1), Token);

        // Assert
        Assert.Equal([VaultMessages.PaymentOverdueToUpload], output.Errors);
        Assert.Equal(deletedAt, _account.VaultDeletedAt);
        Assert.Empty(_envelopes.Query());
    }

    [UnitFact]
    public async Task GivenAVaultTheServerDeleted_WhenADeviceCreatesANewVaultNamingNoKeyVersion_ThenItIsToldTheVaultWasDeleted()
    {
        // Arrange
        _account.VaultDeletedAt = SignInTestBed.Now.AddDays(-3);
        SubscriptionIs(active: true);

        // Act
        var output = await Handler().HandleAsync(Command(_account), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.VaultDeleted], output.Errors);
        Assert.NotNull(_account.VaultDeletedAt);
        Assert.Empty(_envelopes.Query());
    }

    [UnitFact]
    public async Task GivenANewVault_WhenItIsCreatedNamingAKeyVersion_ThenItStartsAtTheFirst()
    {
        // Arrange
        var command = Command(_account, x => x.VaultKeyVersion = 4);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.All(_envelopes.Query().ToList(), envelope => Assert.Equal(1, envelope.VaultKeyVersion));
        _allowance.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAKeyVersionBelowTheFirst_WhenAVaultIsCreated_ThenItIsRefused()
    {
        // Arrange
        var command = Command(_account, x => x.VaultKeyVersion = 0);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.VaultKeyVersionInvalid], output.Errors);
    }
}
