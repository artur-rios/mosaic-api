using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Moving;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Vault;

public class NewVaultTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private static byte[] Bytes(int length) => [.. Enumerable.Repeat((byte)7, length)];

    private static WrappedVaultKey Envelope(int wrapped = 73, int salt = 16, int opsLimit = 3,
        long memLimit = 256L * 1024 * 1024) => new(Bytes(wrapped), Bytes(salt), opsLimit, memLimit);

    private static WrappedContentKey ContentKey(Guid? id = null, int wrapped = 73,
        ContentKeyKind kind = ContentKeyKind.Personal) => new(id ?? Guid.NewGuid(), Bytes(wrapped), kind);

    private static WrappedContentKey ProjectKey(Guid? id = null) => ContentKey(id, kind: ContentKeyKind.Project);

    [UnitFact]
    public void GivenTwoEnvelopesAndAPersonalKey_WhenChecked_ThenTheVaultIsWithinBounds()
    {
        // Act
        var vault = new NewVault(Envelope(), Envelope(), [ContentKey()]);

        // Assert
        Assert.True(vault.IsWithinBounds);
    }

    public static TheoryData<WrappedVaultKey> OutOfBoundsEnvelopes() =>
    [
        Envelope(wrapped: 0),
        Envelope(wrapped: WrappedVaultKey.MaximumWrappedKeyLength + 1),
        Envelope(salt: WrappedVaultKey.MinimumSaltLength - 1),
        Envelope(salt: WrappedVaultKey.MaximumSaltLength + 1),
        Envelope(opsLimit: 0),
        Envelope(memLimit: WrappedVaultKey.MinimumMemLimit - 1),
        Envelope(memLimit: WrappedVaultKey.MaximumMemLimit + 1)
    ];

    [UnitTheory]
    [MemberData(nameof(OutOfBoundsEnvelopes))]
    public void GivenAnEnvelopeOutOfBounds_WhenAVaultIsCheckedOrStored_ThenItIsRefused(WrappedVaultKey envelope)
    {
        // Act
        var store = () => VaultEnvelope.Of(1, VaultEnvelopeKind.Passphrase, envelope, s_now);

        // Assert
        Assert.False(envelope.IsWithinBounds);
        Assert.False(new NewVault(Envelope(), envelope, [ContentKey()]).IsWithinBounds);
        Assert.Throws<ArgumentException>(store);
    }

    [UnitFact]
    public void GivenAnEnvelopeWithinBounds_WhenStored_ThenTheEnvelopeHoldsItForTheAccount()
    {
        // Arrange
        var key = Envelope();

        // Act
        var envelope = VaultEnvelope.Of(42, VaultEnvelopeKind.Recovery, key, s_now);

        // Assert
        Assert.Equal(42, envelope.AccountId);
        Assert.Equal(VaultEnvelopeKind.Recovery, envelope.Kind);
        Assert.Same(key.WrappedKey, envelope.WrappedKey);
        Assert.Same(key.Salt, envelope.Salt);
        Assert.Equal(3, envelope.OpsLimit);
        Assert.Equal(256L * 1024 * 1024, envelope.MemLimit);
        Assert.Equal(s_now, envelope.UpdatedAt);
    }

    [UnitFact]
    public void GivenAContentKeyWithinBounds_WhenStored_ThenItKeepsItsIdentifierAndIsNotRetired()
    {
        // Arrange
        var id = Guid.NewGuid();

        // Act
        var key = global::ArturRios.Mosaic.Domain.Entities.ContentKey.Of(42, ContentKey(id));

        // Assert
        Assert.Equal(id, key.PublicId);
        Assert.Equal(42, key.AccountId);
        Assert.Equal(73, key.WrappedKey.Length);
        Assert.Equal(ContentKeyKind.Personal, key.Kind);
        Assert.Null(key.RetiredAt);
    }

    [UnitFact]
    public void GivenAProjectsContentKey_WhenStored_ThenItKeepsItsKind()
    {
        // Act
        var key = global::ArturRios.Mosaic.Domain.Entities.ContentKey.Of(42, ProjectKey());

        // Assert
        Assert.Equal(ContentKeyKind.Project, key.Kind);
    }

    public static TheoryData<WrappedContentKey> OutOfBoundsContentKeys() =>
    [
        ContentKey(Guid.Empty),
        ContentKey(wrapped: 0),
        ContentKey(wrapped: WrappedContentKey.MaximumWrappedKeyLength + 1),
        ContentKey(kind: 0),
        ContentKey(kind: (ContentKeyKind)3)
    ];

    [UnitTheory]
    [MemberData(nameof(OutOfBoundsContentKeys))]
    public void GivenAContentKeyOutOfBounds_WhenAVaultIsCheckedOrStored_ThenItIsRefused(WrappedContentKey key)
    {
        // Arrange: beside the personal key, as a project's key unless its kind is the problem.
        var other = key.Kind == ContentKeyKind.Personal ? key with { Kind = ContentKeyKind.Project } : key;

        // Act
        var store = () => global::ArturRios.Mosaic.Domain.Entities.ContentKey.Of(1, key);

        // Assert
        Assert.False(key.IsWithinBounds);
        Assert.False(new NewVault(Envelope(), Envelope(), [ContentKey(), other]).IsWithinBounds);
        Assert.Throws<ArgumentException>(store);
    }

    [UnitFact]
    public void GivenNoContentKeyTooManyOrARepeatedOne_WhenChecked_ThenTheVaultIsOutOfBounds()
    {
        // Arrange
        var id = Guid.NewGuid();

        // Act
        var none = new NewVault(Envelope(), Envelope(), []);
        var tooMany = new NewVault(Envelope(), Envelope(),
            [ContentKey(), .. Enumerable.Range(0, NewVault.MaximumContentKeys).Select(_ => ProjectKey())]);
        var repeated = new NewVault(Envelope(), Envelope(), [ContentKey(id), ProjectKey(id)]);
        var most = new NewVault(Envelope(), Envelope(),
            [ContentKey(), .. Enumerable.Range(0, NewVault.MaximumContentKeys - 1).Select(_ => ProjectKey())]);

        // Assert
        Assert.False(none.IsWithinBounds);
        Assert.False(tooMany.IsWithinBounds);
        Assert.False(repeated.IsWithinBounds);
        Assert.True(most.IsWithinBounds);
    }

    public static TheoryData<ContentKeyKind[]> KindsWithoutOnePersonalKey() =>
    [
        new([ContentKeyKind.Project]),
        new([ContentKeyKind.Project, ContentKeyKind.Project]),
        new([ContentKeyKind.Personal, ContentKeyKind.Personal]),
        new([ContentKeyKind.Personal, ContentKeyKind.Project, ContentKeyKind.Personal])
    ];

    [UnitTheory]
    [MemberData(nameof(KindsWithoutOnePersonalKey))]
    public void GivenNoPersonalKeyOrMoreThanOne_WhenChecked_ThenTheVaultIsOutOfBounds(ContentKeyKind[] kinds)
    {
        // Act
        var vault = new NewVault(Envelope(), Envelope(), [.. kinds.Select(kind => ContentKey(kind: kind))]);

        // Assert
        Assert.False(vault.IsWithinBounds);
    }

    [UnitFact]
    public void GivenOnePersonalKeyAndProjectsKeys_WhenChecked_ThenTheVaultIsWithinBounds()
    {
        // Act
        var vault = new NewVault(Envelope(), Envelope(), [ProjectKey(), ContentKey(), ProjectKey()]);

        // Assert
        Assert.True(vault.IsWithinBounds);
    }

    private static FormerDeviceKey Former(Guid? id = null) =>
        new(id ?? Guid.NewGuid(), DeviceKind.Full, "Laptop", Bytes(32));

    [UnitFact]
    public void GivenFormerDevicesWithinBounds_WhenChecked_ThenTheVaultIsWithinBounds()
    {
        // Act
        var vault = new NewVault(Envelope(), Envelope(), [ContentKey()]) { FormerDevices = [Former(), Former()] };

        // Assert
        Assert.True(vault.IsWithinBounds);
    }

    [UnitFact]
    public void GivenTwoFormerDevicesWithOneIdentifier_WhenChecked_ThenTheVaultIsOutOfBounds()
    {
        // Arrange
        var id = Guid.NewGuid();

        // Act
        var vault = new NewVault(Envelope(), Envelope(), [ContentKey()]) { FormerDevices = [Former(id), Former(id)] };

        // Assert
        Assert.False(vault.IsWithinBounds);
    }

    [UnitFact]
    public void GivenMoreFormerDevicesThanKept_WhenChecked_ThenTheVaultIsOutOfBounds()
    {
        // Act
        var vault = new NewVault(Envelope(), Envelope(), [ContentKey()])
        {
            FormerDevices = [.. Enumerable.Range(0, FormerDeviceKey.MaximumCount + 1).Select(_ => Former())]
        };

        // Assert
        Assert.False(vault.IsWithinBounds);
    }
}
