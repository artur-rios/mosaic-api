using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Moving;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Moving;

public class FormerDeviceTests
{
    private static byte[] Key(int length = DeviceRegistration.PublicKeyLength) =>
        [.. Enumerable.Repeat((byte)5, length)];

    [UnitFact]
    public void GivenAFormerDeviceWithinBounds_WhenStored_ThenItKeepsItsIdentifierKindNameAndKey()
    {
        // Arrange
        var key = new FormerDeviceKey(Guid.NewGuid(), DeviceKind.Agent, " Laptop ", Key());

        // Act
        var device = FormerDevice.Of(4, key);

        // Assert
        Assert.True(key.IsWithinBounds);
        Assert.Equal(4, device.AccountId);
        Assert.Equal(key.PublicId, device.PublicId);
        Assert.Equal(DeviceKind.Agent, device.Kind);
        Assert.Equal("Laptop", device.Name);
        Assert.Equal(key.SigningPublicKey, device.SigningPublicKey);
    }

    [UnitFact]
    public void GivenAFormerDeviceWithoutAName_WhenChecked_ThenItIsWithinBounds()
    {
        // Act
        var key = new FormerDeviceKey(Guid.NewGuid(), DeviceKind.Full, null, Key());

        // Assert
        Assert.True(key.IsWithinBounds);
    }

    public static TheoryData<FormerDeviceKey> OutOfBounds() =>
    [
        new FormerDeviceKey(Guid.Empty, DeviceKind.Full, null, Key()),
        new FormerDeviceKey(Guid.NewGuid(), (DeviceKind)9, null, Key()),
        new FormerDeviceKey(Guid.NewGuid(), DeviceKind.Full, " ", Key()),
        new FormerDeviceKey(Guid.NewGuid(), DeviceKind.Full, new string('a', DeviceRegistration.MaximumNameLength + 1), Key()),
        new FormerDeviceKey(Guid.NewGuid(), DeviceKind.Full, null, Key(31)),
        new FormerDeviceKey(Guid.NewGuid(), DeviceKind.Full, null, [])
    ];

    [UnitTheory]
    [MemberData(nameof(OutOfBounds))]
    public void GivenAFormerDeviceOutOfBounds_WhenStored_ThenItIsRefused(FormerDeviceKey key)
    {
        // Act
        var store = () => FormerDevice.Of(4, key);

        // Assert
        Assert.False(key.IsWithinBounds);
        Assert.Throws<ArgumentException>(store);
    }
}
