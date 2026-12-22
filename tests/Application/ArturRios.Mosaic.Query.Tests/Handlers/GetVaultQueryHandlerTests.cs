using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class GetVaultQueryHandlerTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<VaultEnvelope, long> _envelopes = new();

    private GetVaultQueryHandler Handler() => new(_accounts, _envelopes);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Account> AccountAsync()
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-1));
        await _accounts.CreateAsync(account, Token);

        return account;
    }

    private static WrappedVaultKey Key(byte seed, int opsLimit = 3, long memLimit = 268_435_456) =>
        new([.. Enumerable.Repeat(seed, 73)], [.. Enumerable.Repeat((byte)(seed + 1), 16)], opsLimit, memLimit);

    private async Task VaultAsync(Account account, WrappedVaultKey passphrase, WrappedVaultKey recovery)
    {
        await _envelopes.CreateAsync(VaultEnvelope.Of(account.Id, VaultEnvelopeKind.Passphrase, passphrase, s_now), Token);
        await _envelopes.CreateAsync(VaultEnvelope.Of(account.Id, VaultEnvelopeKind.Recovery, recovery, s_now), Token);
    }

    private static GetVaultQuery Query(Account account, DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind };

    [UnitFact]
    public async Task GivenAnAccountWithAVault_WhenAFullDeviceReadsIt_ThenItGetsBothEnvelopesAsStoredInBase64()
    {
        // Arrange
        var account = await AccountAsync();
        var passphrase = Key(1, 4, 65_536);
        var recovery = Key(7);
        await VaultAsync(account, passphrase, recovery);

        // Act
        var output = await Handler().HandleAsync(Query(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.VaultRead], output.Messages);
        var vault = output.Data!;
        Assert.Equal(Convert.ToBase64String(passphrase.WrappedKey), vault.PassphraseEnvelope.WrappedKey);
        Assert.Equal(Convert.ToBase64String(passphrase.Salt), vault.PassphraseEnvelope.Salt);
        Assert.Equal(4, vault.PassphraseEnvelope.OpsLimit);
        Assert.Equal(65_536, vault.PassphraseEnvelope.MemLimit);
        Assert.Equal(Convert.ToBase64String(recovery.WrappedKey), vault.RecoveryEnvelope.WrappedKey);
        Assert.Equal(Convert.ToBase64String(recovery.Salt), vault.RecoveryEnvelope.Salt);
        Assert.Equal(3, vault.RecoveryEnvelope.OpsLimit);
        Assert.Equal(268_435_456, vault.RecoveryEnvelope.MemLimit);
    }

    [UnitFact]
    public async Task GivenAnAccountWithoutAVault_WhenItIsRead_ThenThereIsNoVault()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await Handler().HandleAsync(Query(account), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.VaultNotFound], output.Errors);
        Assert.Null(output.Data);
    }

    [UnitFact]
    public async Task GivenAnotherAccountsVault_WhenAnAccountWithoutOneReadsItsOwn_ThenThereIsNoVault()
    {
        // Arrange
        var other = await AccountAsync();
        await VaultAsync(other, Key(1), Key(2));
        var mine = await AccountAsync();

        // Act
        var output = await Handler().HandleAsync(Query(mine), Token);

        // Assert
        Assert.Equal([VaultMessages.VaultNotFound], output.Errors);
    }

    [UnitFact]
    public async Task GivenTwoAccountsWithVaults_WhenOneIsRead_ThenOnlyItsOwnEnvelopesAreReturned()
    {
        // Arrange
        var other = await AccountAsync();
        await VaultAsync(other, Key(30), Key(40));
        var mine = await AccountAsync();
        await VaultAsync(mine, Key(1), Key(2));

        // Act
        var output = await Handler().HandleAsync(Query(mine), Token);

        // Assert
        Assert.Equal(Convert.ToBase64String(Key(1).WrappedKey), output.Data!.PassphraseEnvelope.WrappedKey);
        Assert.Equal(Convert.ToBase64String(Key(2).WrappedKey), output.Data.RecoveryEnvelope.WrappedKey);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItReadsTheEnvelopes_ThenItIsRefusedAndGetsNothing()
    {
        // Arrange
        var account = await AccountAsync();
        await VaultAsync(account, Key(1), Key(2));

        // Act
        var output = await Handler().HandleAsync(Query(account, DeviceKind.Agent), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.AgentDeviceCannotReadVault], output.Errors);
        Assert.Null(output.Data);
    }

    [UnitFact]
    public async Task GivenAnAccountThatNoLongerExists_WhenItsVaultIsRead_ThenTheAccountIsNotFound()
    {
        // Act
        var output = await Handler().HandleAsync(new GetVaultQuery { AccountId = Guid.NewGuid() }, Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([AccountMessages.AccountNotFound], output.Errors);
    }

    [UnitFact]
    public async Task GivenAnAccountWhoseVaultTheServerDeleted_WhenAFullDeviceReadsIt_ThenItIsGoneWithWhenItWasDeleted()
    {
        // Arrange
        var account = await AccountAsync();
        account.VaultDeletedAt = s_now.AddDays(-2);

        // Act
        var output = await Handler().HandleAsync(Query(account), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.VaultDeleted], output.Errors);
        Assert.Equal(s_now.AddDays(-2), output.Data!.VaultDeletedAt);
    }
}
