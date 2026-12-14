using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class ReplaceVaultKeyCommandHandlerTests
{
    private static readonly Guid s_personalSuccessor = Guid.Parse("0b6f1d2e-3c4a-4b5d-8e6f-7a8b9c0d1e2f");
    private static readonly Guid s_projectSuccessor = Guid.Parse("1c7a2e3f-4d5b-4c6e-9f7a-8b9c0d1e2f3a");

    private readonly KeyReplacementTestBed _bed = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ReplaceVaultKeyCommandHandler Handler() => new(_bed.Bed.Devices, _bed.Claims, _bed.Envelopes,
        _bed.ContentKeys, _bed.Grants, _bed.Pending, _bed.UnitOfWork, _bed.Live.Object, _bed.Bed.Clock,
        _bed.Bed.Logger<ReplaceVaultKeyCommandHandler>());

    private ReplaceVaultKeyCommand Command(Action<ReplaceVaultKeyCommand>? change = null) =>
        _bed.Replacement(s_personalSuccessor, s_projectSuccessor, change);

    private VaultEnvelope Passphrase => _bed.Envelopes.Query().Single(x => x.Kind == VaultEnvelopeKind.Passphrase);

    private void NothingChanged()
    {
        Assert.Equal(1, Passphrase.VaultKeyVersion);
        Assert.Equal(2, _bed.ContentKeys.Query().Count());
        Assert.Null(_bed.Personal.ReplacedAt);
        _bed.Live.Verify(x => x.KeysChangedAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [UnitFact]
    public async Task GivenTheClaimAndTheKeysOfARemovedFullDevice_WhenTheVaultKeyIsReplaced_ThenAllOfItIsStoredAtOnce()
    {
        // Arrange
        await _bed.ClaimAsync();
        var command = Command();

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert: both envelopes hold the new vault key, at the next version.
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.VaultKeyReplaced], output.Messages);
        Assert.Equal(2, output.Data!.VaultKeyVersion);
        Assert.All(_bed.Envelopes.Query(), x => Assert.Equal(2, x.VaultKeyVersion));
        Assert.Equal(Convert.FromBase64String(command.PassphraseEnvelope!.WrappedKey!), Passphrase.WrappedKey);

        // The kept keys are wrapped again and replaced; each successor names the key it replaces.
        Assert.Equal(Convert.FromBase64String(command.ContentKeys![0].WrappedKey!), _bed.Personal.WrappedKey);
        Assert.Equal(SignInTestBed.Now, _bed.Personal.ReplacedAt);
        Assert.Equal(SignInTestBed.Now, _bed.Project.ReplacedAt);
        var personal = _bed.ContentKeys.Query().Single(x => x.PublicId == s_personalSuccessor);
        Assert.Equal(_bed.Personal.Id, personal.ReplacesId);
        Assert.True(personal.IsCurrent);
        Assert.Equal(_bed.Project.Id, _bed.ContentKeys.Query().Single(x => x.PublicId == s_projectSuccessor).ReplacesId);

        // The new vault key is sealed to the full device, the project's successor to the agent that held its key.
        Assert.Single(_bed.Grants.Query(), x => x.DeviceId == _bed.Caller.Id && x.Kind == DeviceKeyGrantKind.VaultKey);
        Assert.Single(_bed.Grants.Query(), x => x.DeviceId == _bed.Agent.Id && x.ContentKey!.PublicId == s_projectSuccessor);

        // The vault key is no longer due; the old content keys are, until they are retired.
        Assert.DoesNotContain(_bed.Pending.Query(), x => x.IsVaultKey);
        Assert.Equal(2, _bed.Pending.Query().Count());
        Assert.False(_bed.UnitOfWork.RolledBack);
        _bed.Live.Verify(x => x.KeysChangedAsync(_bed.Account.PublicId, 2, It.IsAny<CancellationToken>()), Times.Once);
        Assert.All(_bed.Bed.Logs.Entries, entry =>
            Assert.DoesNotContain(command.PassphraseEnvelope.WrappedKey!, entry.ToString(), StringComparison.Ordinal));
    }

    [UnitFact]
    public async Task GivenAReplacementStoredBefore_WhenItIsSentAgain_ThenItAnswersStoredAndChangesNothingMore()
    {
        // Arrange
        await _bed.ClaimAsync();
        await Handler().HandleAsync(Command(), Token);
        _bed.Live.Invocations.Clear();

        // Act
        var output = await Handler().HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.VaultKeyAlreadyReplaced], output.Messages);
        Assert.Equal(2, output.Data!.VaultKeyVersion);
        Assert.Equal(4, _bed.ContentKeys.Query().Count());
        _bed.Live.Verify(x => x.KeysChangedAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [UnitFact]
    public async Task GivenAnotherReplacementStoredMeanwhile_WhenThisOneIsSent_ThenTheVersionChangedAndNothingMoreChanges()
    {
        // Arrange
        await _bed.ClaimAsync();
        await Handler().HandleAsync(Command(), Token);

        // Act: another replacement over the same version, with other envelopes.
        var output = await Handler().HandleAsync(Command(x => x.PassphraseEnvelope = VaultCommands.Envelope(51)), Token);

        // Assert
        Assert.Equal([VaultMessages.VaultKeyVersionChanged], output.Errors);
        Assert.Equal(2, Passphrase.VaultKeyVersion);
    }

    [UnitFact]
    public async Task GivenNoClaim_WhenTheVaultKeyIsReplaced_ThenItIsRefusedAndNothingChanges()
    {
        // Act
        var output = await Handler().HandleAsync(Command(), Token);

        // Assert
        Assert.Equal([VaultMessages.KeyReplacementNotClaimed], output.Errors);
        NothingChanged();
    }

    [UnitFact]
    public async Task GivenAClaimThatExpired_WhenTheVaultKeyIsReplaced_ThenItIsRefusedAndNothingChanges()
    {
        // Arrange
        await _bed.ClaimAsync();
        _bed.Bed.Clock.Advance(KeyReplacementClaim.Lifetime);

        // Act
        var output = await Handler().HandleAsync(Command(), Token);

        // Assert
        Assert.Equal([VaultMessages.KeyReplacementNotClaimed], output.Errors);
        NothingChanged();
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItReplacesTheVaultKey_ThenItIsRefused()
    {
        // Act
        var output = await Handler().HandleAsync(Command(x => x.DeviceKind = DeviceKind.Agent), Token);

        // Assert
        Assert.Equal([VaultMessages.AgentDeviceCannotReplaceKeys], output.Errors);
        NothingChanged();
    }

    [UnitFact]
    public async Task GivenNoFullDeviceRemoved_WhenTheVaultKeyIsReplaced_ThenTheVaultKeyIsNotDue()
    {
        // Arrange
        await _bed.ClaimAsync();
        await _bed.Pending.DeleteAsync(_bed.Pending.Query().Single(x => x.IsVaultKey), Token);

        // Act
        var output = await Handler().HandleAsync(Command(), Token);

        // Assert
        Assert.Equal([VaultMessages.VaultKeyNotDue], output.Errors);
        NothingChanged();
    }

    [UnitTheory]
    [InlineData("missing-seal")]
    [InlineData("missing-successor")]
    [InlineData("missing-key")]
    public async Task GivenAReplacementThatLeavesSomethingOut_WhenItIsSent_ThenTheKeysChangedAndNothingChanges(string which)
    {
        // Arrange: a device paired, or a key made, since the device read them.
        await _bed.ClaimAsync();
        var command = Command(x =>
        {
            switch (which)
            {
                case "missing-seal":
                    x.SealedKeys!.RemoveAt(1);
                    break;
                case "missing-successor":
                    x.ContentKeys!.RemoveAt(3);
                    x.SealedKeys!.RemoveAt(1);
                    break;
                default:
                    x.ContentKeys!.RemoveAt(1);
                    break;
            }
        });

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.Equal([VaultMessages.ContentKeysChanged], output.Errors);
        NothingChanged();
    }

    [UnitFact]
    public async Task GivenTheRemovedDevice_WhenTheNewVaultKeyIsSealedToIt_ThenTheSealIsInvalidAndNothingChanges()
    {
        // Arrange
        await _bed.ClaimAsync();
        var command = Command(x => x.SealedKeys!.Add(KeyReplacementTestBed.Seal(_bed.Removed, null, 43)));

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.Equal([VaultMessages.SealedKeysInvalid], output.Errors);
        NothingChanged();
    }

    [UnitTheory]
    [InlineData("version")]
    [InlineData("envelope")]
    [InlineData("seal-device")]
    [InlineData("replaces")]
    public async Task GivenAReplacementThatIsNotOneMosaicMakes_WhenItIsSent_ThenItIsInvalid(string which)
    {
        // Arrange
        await _bed.ClaimAsync();
        var command = Command(x =>
        {
            switch (which)
            {
                case "version":
                    x.VaultKeyVersion = null;
                    break;
                case "envelope":
                    x.RecoveryEnvelope = null;
                    break;
                case "seal-device":
                    x.SealedKeys![0].DeviceId = "laptop";
                    break;
                default:
                    x.ContentKeys![2].Replaces = "personal";
                    break;
            }
        });

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.Equal([VaultMessages.KeyReplacementInvalid], output.Errors);
        NothingChanged();
    }
}
