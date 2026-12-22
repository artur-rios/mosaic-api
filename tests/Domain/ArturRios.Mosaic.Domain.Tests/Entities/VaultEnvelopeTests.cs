using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Entities;

public class VaultEnvelopeTests
{
    private static readonly DateTimeOffset s_created = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_now = s_created.AddDays(3);

    private static byte[] Bytes(int length, byte fill) => [.. Enumerable.Repeat(fill, length)];

    private static WrappedVaultKey Key(byte fill = 1, int wrapped = 73, int salt = 16, int opsLimit = 3,
        long memLimit = 256L * 1024 * 1024) => new(Bytes(wrapped, fill), Bytes(salt, (byte)(fill + 1)), opsLimit, memLimit);

    private static VaultEnvelope Stored() => VaultEnvelope.Of(5, VaultEnvelopeKind.Passphrase, Key(), s_created);

    [UnitFact]
    public void GivenAStoredEnvelope_WhenReplacedWithAKeyWithinBounds_ThenItHoldsTheNewKeyForTheSameAccountAndKind()
    {
        // Arrange
        var envelope = Stored();
        var key = Key(fill: 9, opsLimit: 4, memLimit: 64L * 1024 * 1024);

        // Act
        envelope.Replace(key, s_now);

        // Assert
        Assert.Equal(5, envelope.AccountId);
        Assert.Equal(VaultEnvelopeKind.Passphrase, envelope.Kind);
        Assert.Equal(key.WrappedKey, envelope.WrappedKey);
        Assert.Equal(key.Salt, envelope.Salt);
        Assert.Equal(4, envelope.OpsLimit);
        Assert.Equal(64L * 1024 * 1024, envelope.MemLimit);
        Assert.Equal(s_now, envelope.UpdatedAt);
    }

    public static TheoryData<WrappedVaultKey> OutOfBoundsKeys() =>
    [
        Key(wrapped: 0),
        Key(wrapped: WrappedVaultKey.MaximumWrappedKeyLength + 1),
        Key(salt: WrappedVaultKey.MinimumSaltLength - 1),
        Key(opsLimit: 0),
        Key(memLimit: WrappedVaultKey.MaximumMemLimit + 1)
    ];

    [UnitTheory]
    [MemberData(nameof(OutOfBoundsKeys))]
    public void GivenAKeyOutOfBounds_WhenAnEnvelopeIsReplacedWithIt_ThenItIsRefusedAndTheEnvelopeIsUnchanged(
        WrappedVaultKey key)
    {
        // Arrange
        var envelope = Stored();
        var before = Key();

        // Act
        var replace = () => envelope.Replace(key, s_now);

        // Assert
        Assert.Throws<ArgumentException>(replace);
        Assert.Equal(before.WrappedKey, envelope.WrappedKey);
        Assert.Equal(before.Salt, envelope.Salt);
        Assert.Equal(s_created, envelope.UpdatedAt);
    }

    [UnitFact]
    public void GivenAStoredEnvelope_WhenAskedWhetherItHoldsAWrappedKey_ThenOnlyItsOwnBytesMatch()
    {
        // Arrange
        var envelope = Stored();

        // Act
        var own = envelope.Holds(Key().WrappedKey);
        var other = envelope.Holds(Key(fill: 2).WrappedKey);
        var shorter = envelope.Holds(Key(wrapped: 72).WrappedKey);
        var none = envelope.Holds([]);

        // Assert
        Assert.True(own);
        Assert.False(other);
        Assert.False(shorter);
        Assert.False(none);
    }
}
