using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Moving;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Moving;

public class VaultMoveTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<VaultMoveKind, string?> ValidTargets() =>
        new()
        {
            { VaultMoveKind.Server, "https://mosaic.example.com" },
            { VaultMoveKind.Server, "http://localhost:8080/" },
            { VaultMoveKind.Device, null },
            { VaultMoveKind.Folder, null },
            { VaultMoveKind.Folder, "Shared/Mosaic" },
            { VaultMoveKind.Dropbox, null },
            { VaultMoveKind.OneDrive, null }
        };

    [UnitTheory]
    [MemberData(nameof(ValidTargets))]
    public void GivenATargetTheServerRecords_WhenChecked_ThenItIsValid(VaultMoveKind kind, string? address)
    {
        // Act
        var target = new VaultMoveTarget(kind, address);

        // Assert
        Assert.True(target.IsValid);
    }

    public static TheoryData<VaultMoveKind, string?> InvalidTargets() =>
        new()
        {
            { VaultMoveKind.Server, null },
            { VaultMoveKind.Server, "" },
            { VaultMoveKind.Server, "mosaic.example.com" },
            { VaultMoveKind.Server, "ftp://mosaic.example.com" },
            { VaultMoveKind.Server, "https://user:secret@mosaic.example.com" },
            { VaultMoveKind.Server, "https://example.com/" + new string('a', VaultMoveTarget.MaximumAddressLength) },
            { VaultMoveKind.Device, "https://mosaic.example.com" },
            { VaultMoveKind.Folder, "   " },
            { VaultMoveKind.Dropbox, new string('a', VaultMoveTarget.MaximumAddressLength + 1) },
            { (VaultMoveKind)99, null }
        };

    [UnitTheory]
    [MemberData(nameof(InvalidTargets))]
    public void GivenATargetTheServerDoesNotRecord_WhenAMoveIsMadeOfIt_ThenItIsRefused(VaultMoveKind kind,
        string? address)
    {
        // Arrange
        var target = new VaultMoveTarget(kind, address);

        // Act
        var make = () => VaultMove.Of(1, 3, target, s_now);

        // Assert
        Assert.False(target.IsValid);
        Assert.Throws<ArgumentException>(make);
    }

    [UnitFact]
    public void GivenAValidTarget_WhenAMoveIsMadeOfIt_ThenItRecordsWhereByWhichDeviceAndWhen()
    {
        // Arrange
        var target = new VaultMoveTarget(VaultMoveKind.Server, "https://mosaic.example.com");

        // Act
        var move = VaultMove.Of(7, 3, target, s_now);

        // Assert
        Assert.Equal(7, move.AccountId);
        Assert.Equal(3, move.DeviceId);
        Assert.Equal(s_now, move.MovedAt);
        Assert.True(move.Target.IsSameAs(target));
    }

    [UnitFact]
    public void GivenTwoTargets_WhenCompared_ThenTheyAreTheSameOnlyWithTheSameKindAndAddress()
    {
        // Arrange
        var target = new VaultMoveTarget(VaultMoveKind.Server, "https://a.example.com");

        // Act & Assert
        Assert.True(target.IsSameAs(new VaultMoveTarget(VaultMoveKind.Server, "https://a.example.com")));
        Assert.False(target.IsSameAs(new VaultMoveTarget(VaultMoveKind.Server, "https://b.example.com")));
        Assert.False(target.IsSameAs(new VaultMoveTarget(VaultMoveKind.Device, null)));
    }
}
