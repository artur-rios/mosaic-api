using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class ReplacePassphraseEnvelopeCommandHandlerTests
{
    private static readonly DateTimeOffset s_created = SignInTestBed.Now.AddDays(-2);

    private readonly SignInTestBed _bed = new();
    private readonly AsyncFakeRepository<VaultEnvelope, long> _envelopes = new();
    private readonly Account _account;
    private readonly Account _otherAccount;

    public ReplacePassphraseEnvelopeCommandHandlerTests()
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

    /// <summary>The vault <see cref="VaultCommands.Create" /> stores: passphrase envelope 1, recovery envelope 3.</summary>
    private async Task StoreVaultAsync(Account account)
    {
        static WrappedVaultKey Read(VaultEnvelopeInput input) => new(Convert.FromBase64String(input.WrappedKey!),
            Convert.FromBase64String(input.Salt!), input.OpsLimit!.Value, input.MemLimit!.Value);

        await _envelopes.CreateRangeAsync(
        [
            VaultEnvelope.Of(account.Id, VaultEnvelopeKind.Passphrase, Read(VaultCommands.Envelope(1)), s_created),
            VaultEnvelope.Of(account.Id, VaultEnvelopeKind.Recovery, Read(VaultCommands.Envelope(3)), s_created)
        ], Token);
    }

    private VaultEnvelope EnvelopeOf(Account account, VaultEnvelopeKind kind) =>
        _envelopes.Query().Single(x => x.AccountId == account.Id && x.Kind == kind);

    private ReplacePassphraseEnvelopeCommandHandler Handler(IAsyncRepository<VaultEnvelope, long>? envelopes = null) =>
        new(_bed.Accounts, envelopes ?? _envelopes, _bed.Limiter.Object, _bed.Clock,
            _bed.Logger<ReplacePassphraseEnvelopeCommandHandler>());

    private static ReplacePassphraseEnvelopeCommand Command(Account account,
        Action<ReplacePassphraseEnvelopeCommand>? change = null) => VaultCommands.Replace(account.PublicId, change);

    private void Unchanged(Account account)
    {
        var passphrase = EnvelopeOf(account, VaultEnvelopeKind.Passphrase);
        Assert.Equal(Convert.FromBase64String(VaultCommands.Envelope(1).WrappedKey!), passphrase.WrappedKey);
        Assert.Equal(Convert.FromBase64String(VaultCommands.Envelope(1).Salt!), passphrase.Salt);
        Assert.Equal(s_created, passphrase.UpdatedAt);
        RecoveryUnchanged(account);
    }

    private void RecoveryUnchanged(Account account)
    {
        var recovery = EnvelopeOf(account, VaultEnvelopeKind.Recovery);
        Assert.Equal(Convert.FromBase64String(VaultCommands.Envelope(3).WrappedKey!), recovery.WrappedKey);
        Assert.Equal(Convert.FromBase64String(VaultCommands.Envelope(3).Salt!), recovery.Salt);
        Assert.Equal(s_created, recovery.UpdatedAt);
    }

    private void NothingSecretWasLogged(ReplacePassphraseEnvelopeCommand command)
    {
        var secrets = new[]
        {
            command.PassphraseEnvelope?.WrappedKey, command.PassphraseEnvelope?.Salt, command.ReplacedWrappedKey,
            VaultCommands.Envelope(3).WrappedKey
        }.OfType<string>().ToList();

        Assert.All(_bed.Logs.Entries, entry => Assert.All(secrets,
            secret => Assert.False(entry.ToString().Contains(secret, StringComparison.Ordinal),
                "A log entry holds a wrapped key or a salt.")));
    }

    [UnitFact]
    public async Task GivenAVault_WhenAFullDeviceReplacesThePassphraseEnvelopeItRead_ThenOnlyThatEnvelopeHoldsTheNewKey()
    {
        // Arrange
        await StoreVaultAsync(_account);
        await StoreVaultAsync(_otherAccount);
        var command = Command(_account, x => x.PassphraseEnvelope!.OpsLimit = 4);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.PassphraseEnvelopeReplaced], output.Messages);
        Assert.True(output.Data!.Replaced);
        var passphrase = EnvelopeOf(_account, VaultEnvelopeKind.Passphrase);
        Assert.Equal(Convert.FromBase64String(command.PassphraseEnvelope!.WrappedKey!), passphrase.WrappedKey);
        Assert.Equal(Convert.FromBase64String(command.PassphraseEnvelope.Salt!), passphrase.Salt);
        Assert.Equal(4, passphrase.OpsLimit);
        Assert.Equal(VaultCommands.MemLimit, passphrase.MemLimit);
        Assert.Equal(SignInTestBed.Now, passphrase.UpdatedAt);
        RecoveryUnchanged(_account);
        Unchanged(_otherAccount);
        Assert.Equal(4, _envelopes.Query().Count());
        _bed.Limiter.Verify(x => x.TryAcquire(ReplacePassphraseEnvelopeCommandHandler.RateLimitScope,
            _account.PublicId.ToString()), Times.Once);
        NothingSecretWasLogged(command);
    }

    [UnitFact]
    public async Task GivenTheEnvelopeWasReplacedSinceTheDeviceReadIt_WhenItReplacesIt_ThenItIsAConflictAndNothingChanges()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var command = Command(_account, x => x.ReplacedWrappedKey = VaultCommands.Envelope(2).WrappedKey);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.PassphraseEnvelopeChanged], output.Errors);
        Unchanged(_account);
        NothingSecretWasLogged(command);
    }

    [UnitFact]
    public async Task GivenTheRecoveryEnvelopesKey_WhenADeviceNamesItAsTheReplacedOne_ThenItIsAConflictAndNothingChanges()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var command = Command(_account, x => x.ReplacedWrappedKey = VaultCommands.Envelope(3).WrappedKey);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.Equal([VaultMessages.PassphraseEnvelopeChanged], output.Errors);
        Unchanged(_account);
    }

    [UnitFact]
    public async Task GivenAnotherReplacementSavedFirst_WhenTheUpdateFailsOnTheConcurrencyCheck_ThenItIsAConflict()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var envelopes = new FailingUpdates<VaultEnvelope>(_envelopes, RelationalErrors.ConcurrencyMessage);

        // Act
        var output = await Handler(envelopes).HandleAsync(Command(_account), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.PassphraseEnvelopeChanged], output.Errors);
        Assert.Equal(1, envelopes.Updates);
    }

    [UnitFact]
    public async Task GivenTheEnvelopeCannotBeSaved_WhenReplaced_ThenItIsUnavailable()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var envelopes = new FailingUpdates<VaultEnvelope>(_envelopes, RelationalErrors.TransientMessage);
        var command = Command(_account);

        // Act
        var output = await Handler(envelopes).HandleAsync(command, Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.PassphraseChangeUnavailable], output.Errors);
        NothingSecretWasLogged(command);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItReplacesThePassphraseEnvelope_ThenItIsRefusedBeforeAnythingIsRead()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var command = Command(_account, x => x.DeviceKind = DeviceKind.Agent);

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.AgentDeviceCannotChangePassphrase], output.Errors);
        Unchanged(_account);
        _bed.Limiter.Verify(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenAnEnvelopeThatIsNotOneMosaicMakes_WhenReplaced_ThenItSaysSoAndNothingChanges()
    {
        // Arrange
        await StoreVaultAsync(_account);
        var command = Command(_account, x => x.PassphraseEnvelope!.Salt = VaultCommands.Bytes(4, 2));

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.Equal([VaultMessages.EnvelopeInvalid], output.Errors);
        Unchanged(_account);
        _bed.Limiter.Verify(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenAnAccountWithoutAVault_WhenItsDeviceReplacesThePassphraseEnvelope_ThenThereIsNoVault()
    {
        // Act
        var output = await Handler().HandleAsync(Command(_account), Token);

        // Assert
        Assert.Equal([VaultMessages.VaultNotFound], output.Errors);
        Assert.Empty(_envelopes.Query());
    }

    [UnitFact]
    public async Task GivenAnAccountThatNoLongerExists_WhenItsDeviceReplacesThePassphraseEnvelope_ThenItIsNotFound()
    {
        // Act
        var output = await Handler().HandleAsync(VaultCommands.Replace(Guid.NewGuid()), Token);

        // Assert
        Assert.Equal([AccountMessages.AccountNotFound], output.Errors);
    }

    [UnitFact]
    public async Task GivenTheAccountSpentItsBudget_WhenItsDeviceReplacesThePassphraseEnvelope_ThenItWaitsAndNothingChanges()
    {
        // Arrange
        await StoreVaultAsync(_account);
        _bed.Limiter.Setup(x => x.TryAcquire(ReplacePassphraseEnvelopeCommandHandler.RateLimitScope,
            _account.PublicId.ToString())).Returns(false);

        // Act
        var output = await Handler().HandleAsync(Command(_account), Token);

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        var limited = Assert.IsAssignableFrom<IRateLimitedOutput>(output);
        Assert.Equal(TimeSpan.FromMinutes(5), limited.RetryAfter);
        Unchanged(_account);
    }
}
