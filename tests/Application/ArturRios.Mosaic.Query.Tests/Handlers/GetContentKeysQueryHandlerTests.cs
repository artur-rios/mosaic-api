using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class GetContentKeysQueryHandlerTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<ContentKey, long> _contentKeys = new();
    private readonly AsyncFakeRepository<DeviceKeyGrant, long> _grants = new();

    private GetContentKeysQueryHandler Handler() => new(_accounts, _contentKeys, _grants);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Account> AccountAsync()
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-1));
        await _accounts.CreateAsync(account, Token);

        return account;
    }

    private async Task<ContentKey> KeyAsync(Account account, Guid id, byte seed, DateTimeOffset? retiredAt = null,
        ContentKeyKind kind = ContentKeyKind.Project)
    {
        var key = ContentKey.Of(account.Id, new WrappedContentKey(id, Bytes(seed), kind));
        key.RetiredAt = retiredAt;
        await _contentKeys.CreateAsync(key, Token);

        return key;
    }

    private static byte[] Bytes(byte seed) => [.. Enumerable.Repeat(seed, 73)];

    private static GetContentKeysQuery Query(Account account, DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind };

    [UnitFact]
    public async Task GivenAVaultsContentKeys_WhenAFullDeviceReadsThem_ThenItGetsEachWrappedKeySortedByIdentifier()
    {
        // Arrange
        var account = await AccountAsync();
        var second = Guid.Parse("b2222222-0000-4000-8000-000000000000");
        var first = Guid.Parse("a1111111-0000-4000-8000-000000000000");
        await KeyAsync(account, second, 2, kind: ContentKeyKind.Personal);
        await KeyAsync(account, first, 1);

        // Act
        var output = await Handler().HandleAsync(Query(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.ContentKeysRead], output.Messages);
        Assert.Equal([first, second], output.Data!.ContentKeys.Select(x => x.Id));
        Assert.Equal(Convert.ToBase64String(Bytes(1)), output.Data.ContentKeys[0].WrappedKey);
        Assert.Equal(Convert.ToBase64String(Bytes(2)), output.Data.ContentKeys[1].WrappedKey);
        Assert.Equal(["Project", "Personal"], output.Data.ContentKeys.Select(x => x.Kind));
    }

    [UnitFact]
    public async Task GivenARetiredContentKey_WhenTheKeysAreRead_ThenItIsLeftOut()
    {
        // Arrange
        var account = await AccountAsync();
        var current = Guid.NewGuid();
        await KeyAsync(account, current, 1);
        await KeyAsync(account, Guid.NewGuid(), 2, s_now);

        // Act
        var output = await Handler().HandleAsync(Query(account), Token);

        // Assert
        Assert.Equal([current], output.Data!.ContentKeys.Select(x => x.Id));
    }

    [UnitFact]
    public async Task GivenTwoAccountsKeys_WhenOneReadsItsKeys_ThenItGetsOnlyItsOwn()
    {
        // Arrange
        var other = await AccountAsync();
        var shared = Guid.NewGuid();
        await KeyAsync(other, shared, 9);
        await KeyAsync(other, Guid.NewGuid(), 9);
        var mine = await AccountAsync();
        await KeyAsync(mine, shared, 1);

        // Act
        var output = await Handler().HandleAsync(Query(mine), Token);

        // Assert
        var key = Assert.Single(output.Data!.ContentKeys);
        Assert.Equal(shared, key.Id);
        Assert.Equal(Convert.ToBase64String(Bytes(1)), key.WrappedKey);
    }

    [UnitFact]
    public async Task GivenAnAccountWithoutAVault_WhenTheKeysAreRead_ThenThereAreNone()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await Handler().HandleAsync(Query(account), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Empty(output.Data!.ContentKeys);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItReadsTheKeys_ThenItGetsNoKeyWrappedByTheVaultKey()
    {
        // Arrange
        var account = await AccountAsync();
        await KeyAsync(account, Guid.NewGuid(), 1);

        // Act
        var output = await Handler().HandleAsync(Query(account, DeviceKind.Agent), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Empty(output.Data!.ContentKeys);
    }

    [UnitFact]
    public async Task GivenAnAccountThatNoLongerExists_WhenItsKeysAreRead_ThenTheAccountIsNotFound()
    {
        // Act
        var output = await Handler().HandleAsync(new GetContentKeysQuery { AccountId = Guid.NewGuid() }, Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([AccountMessages.AccountNotFound], output.Errors);
    }

    [UnitTheory]
    [InlineData(DeviceKind.Full)]
    [InlineData(DeviceKind.Agent)]
    public async Task GivenAVaultTheServerDeleted_WhenADeviceReadsItsKeys_ThenItIsGoneWithWhenItWasDeleted(DeviceKind kind)
    {
        // Arrange
        var account = await AccountAsync();
        account.VaultDeletedAt = s_now.AddDays(-1);

        // Act
        var output = await Handler().HandleAsync(Query(account, kind), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.VaultDeleted], output.Errors);
        Assert.Equal(s_now.AddDays(-1), output.Data!.VaultDeletedAt);
        Assert.Empty(output.Data.SealedKeys);
    }
}
