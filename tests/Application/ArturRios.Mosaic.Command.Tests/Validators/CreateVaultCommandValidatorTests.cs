using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Moving;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Validators;

public class CreateVaultCommandValidatorTests
{
    private static readonly CreateVaultCommandValidator s_validator = new();

    private static List<string> ErrorsOf(CreateVaultCommand command) =>
        [.. s_validator.Validate(command).Errors.Select(error => error.ErrorMessage)];

    [UnitFact]
    public void GivenBothEnvelopesAndAPersonalContentKey_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var errors = ErrorsOf(VaultCommands.Create(Guid.NewGuid()));

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public void GivenTheMostContentKeysAVaultIsCreatedWith_WhenValidated_ThenThereIsNoError()
    {
        // Arrange
        var command = VaultCommands.Create(Guid.NewGuid(), x => x.ContentKeys =
        [
            VaultCommands.ContentKey(),
            .. Enumerable.Range(0, NewVault.MaximumContentKeys - 1).Select(_ => VaultCommands.ProjectKey())
        ]);

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Empty(errors);
    }

    [UnitTheory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void GivenAMissingEnvelope_WhenValidated_ThenItSaysBothAreNeeded(bool passphrase, bool recovery)
    {
        // Arrange
        var command = VaultCommands.Create(Guid.NewGuid(), x =>
        {
            x.PassphraseEnvelope = passphrase ? x.PassphraseEnvelope : null;
            x.RecoveryEnvelope = recovery ? x.RecoveryEnvelope : null;
        });

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.EnvelopesRequired], errors);
    }

    public static TheoryData<string> BrokenEnvelopes() =>
    [
        "no wrapped key", "wrapped key not base64", "wrapped key too long", "no salt", "salt too short", "salt too long",
        "no ops limit", "ops limit zero", "no mem limit", "mem limit too small", "mem limit too large"
    ];

    private static void Break(VaultEnvelopeInput envelope, string how)
    {
        switch (how)
        {
            case "no wrapped key":
                envelope.WrappedKey = null;
                break;
            case "wrapped key not base64":
                envelope.WrappedKey = "not base64!";
                break;
            case "wrapped key too long":
                envelope.WrappedKey = VaultCommands.Bytes(WrappedVaultKey.MaximumWrappedKeyLength + 1, 1);
                break;
            case "no salt":
                envelope.Salt = "";
                break;
            case "salt too short":
                envelope.Salt = VaultCommands.Bytes(WrappedVaultKey.MinimumSaltLength - 1, 1);
                break;
            case "salt too long":
                envelope.Salt = VaultCommands.Bytes(WrappedVaultKey.MaximumSaltLength + 1, 1);
                break;
            case "no ops limit":
                envelope.OpsLimit = null;
                break;
            case "ops limit zero":
                envelope.OpsLimit = 0;
                break;
            case "no mem limit":
                envelope.MemLimit = null;
                break;
            case "mem limit too small":
                envelope.MemLimit = WrappedVaultKey.MinimumMemLimit - 1;
                break;
            default:
                envelope.MemLimit = WrappedVaultKey.MaximumMemLimit + 1;
                break;
        }
    }

    [UnitTheory]
    [MemberData(nameof(BrokenEnvelopes))]
    public void GivenAPassphraseEnvelopeThatIsNotOneMosaicMakes_WhenValidated_ThenItIsRefused(string how)
    {
        // Arrange
        var command = VaultCommands.Create(Guid.NewGuid(), x => Break(x.PassphraseEnvelope!, how));

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.EnvelopeInvalid], errors);
    }

    [UnitTheory]
    [MemberData(nameof(BrokenEnvelopes))]
    public void GivenARecoveryEnvelopeThatIsNotOneMosaicMakes_WhenValidated_ThenItIsRefused(string how)
    {
        // Arrange
        var command = VaultCommands.Create(Guid.NewGuid(), x => Break(x.RecoveryEnvelope!, how));

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.EnvelopeInvalid], errors);
    }

    [UnitFact]
    public void GivenTheBoundariesOfAnEnvelope_WhenValidated_ThenThereIsNoError()
    {
        // Arrange
        var command = VaultCommands.Create(Guid.NewGuid(), x =>
        {
            x.PassphraseEnvelope = VaultCommands.Envelope(1, envelope =>
            {
                envelope.WrappedKey = VaultCommands.Bytes(WrappedVaultKey.MaximumWrappedKeyLength, 1);
                envelope.Salt = VaultCommands.Bytes(WrappedVaultKey.MinimumSaltLength, 1);
                envelope.OpsLimit = WrappedVaultKey.MinimumOpsLimit;
                envelope.MemLimit = WrappedVaultKey.MinimumMemLimit;
            });
            x.RecoveryEnvelope = VaultCommands.Envelope(3, envelope =>
            {
                envelope.WrappedKey = VaultCommands.Bytes(1, 1);
                envelope.Salt = VaultCommands.Bytes(WrappedVaultKey.MaximumSaltLength, 1);
                envelope.MemLimit = WrappedVaultKey.MaximumMemLimit;
            });
        });

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public void GivenNoContentKey_WhenValidated_ThenItAsksForThePersonalOne()
    {
        // Act
        var none = ErrorsOf(VaultCommands.Create(Guid.NewGuid(), x => x.ContentKeys = []));
        var missing = ErrorsOf(VaultCommands.Create(Guid.NewGuid(), x => x.ContentKeys = null));

        // Assert
        Assert.Equal([VaultMessages.ContentKeysRequired], none);
        Assert.Equal([VaultMessages.ContentKeysRequired], missing);
    }

    [UnitFact]
    public void GivenMoreContentKeysThanAVaultIsCreatedWith_WhenValidated_ThenItIsRefused()
    {
        // Arrange
        var command = VaultCommands.Create(Guid.NewGuid(), x => x.ContentKeys =
        [
            VaultCommands.ContentKey(),
            .. Enumerable.Range(0, NewVault.MaximumContentKeys).Select(_ => VaultCommands.ProjectKey())
        ]);

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.TooManyContentKeys], errors);
    }

    public static TheoryData<string?, string?, string?> BrokenContentKeys() => new()
    {
        { null, VaultCommands.Bytes(73, 1), VaultCommands.Project },
        { "not-a-uuid", VaultCommands.Bytes(73, 1), VaultCommands.Project },
        { Guid.Empty.ToString(), VaultCommands.Bytes(73, 1), VaultCommands.Project },
        { "5d2a9e1c7b444c1a8f3e2a6b9c0d1e2f", VaultCommands.Bytes(73, 1), VaultCommands.Project },
        { "9a1b2c3d-0000-4000-8000-000000000001", null, VaultCommands.Project },
        { "9a1b2c3d-0000-4000-8000-000000000001", "%%%", VaultCommands.Project },
        {
            "9a1b2c3d-0000-4000-8000-000000000001",
            VaultCommands.Bytes(WrappedContentKey.MaximumWrappedKeyLength + 1, 1), VaultCommands.Project
        },
        { "9a1b2c3d-0000-4000-8000-000000000001", VaultCommands.Bytes(73, 1), null },
        { "9a1b2c3d-0000-4000-8000-000000000001", VaultCommands.Bytes(73, 1), "" },
        { "9a1b2c3d-0000-4000-8000-000000000001", VaultCommands.Bytes(73, 1), "project" },
        { "9a1b2c3d-0000-4000-8000-000000000001", VaultCommands.Bytes(73, 1), "2" },
        { "9a1b2c3d-0000-4000-8000-000000000001", VaultCommands.Bytes(73, 1), "Agent" }
    };

    [UnitTheory]
    [MemberData(nameof(BrokenContentKeys))]
    public void GivenAContentKeyThatIsNotOneMosaicMakes_WhenValidated_ThenItIsRefused(string? id, string? wrappedKey,
        string? kind)
    {
        // Arrange
        var command = VaultCommands.Create(Guid.NewGuid(), x => x.ContentKeys =
            [VaultCommands.ContentKey(), new ContentKeyInput { Id = id, WrappedKey = wrappedKey, Kind = kind }]);

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.ContentKeyInvalid], errors);
    }

    [UnitFact]
    public void GivenTwoContentKeysWithOneIdentifier_WhenValidated_ThenItIsRefused()
    {
        // Arrange
        var id = Guid.NewGuid();
        var command = VaultCommands.Create(Guid.NewGuid(), x => x.ContentKeys =
        [
            VaultCommands.ContentKey(id, 1),
            new ContentKeyInput
            {
                Id = id.ToString().ToUpperInvariant(), WrappedKey = VaultCommands.Bytes(73, 2),
                Kind = VaultCommands.Project
            }
        ]);

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.ContentKeyRepeated], errors);
    }

    public static TheoryData<string[]> KindsWithoutOnePersonalKey() =>
    [
        new([VaultCommands.Project]),
        new([VaultCommands.Project, VaultCommands.Project]),
        new([VaultCommands.Personal, VaultCommands.Personal]),
        new([VaultCommands.Personal, VaultCommands.Project, VaultCommands.Personal])
    ];

    [UnitTheory]
    [MemberData(nameof(KindsWithoutOnePersonalKey))]
    public void GivenNoPersonalContentKeyOrMoreThanOne_WhenValidated_ThenItAsksForExactlyOne(string[] kinds)
    {
        // Arrange
        var command = VaultCommands.Create(Guid.NewGuid(), x => x.ContentKeys =
            [.. kinds.Select(kind => VaultCommands.ContentKey(Guid.NewGuid(), kind: kind))]);

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.PersonalKeyRequired], errors);
    }

    [UnitFact]
    public void GivenThePersonalKeyAfterProjectsKeys_WhenValidated_ThenThereIsNoError()
    {
        // Arrange
        var command = VaultCommands.Create(Guid.NewGuid(), x => x.ContentKeys =
            [VaultCommands.ProjectKey(), VaultCommands.ProjectKey(), VaultCommands.ContentKey()]);

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public void GivenFormerDevicesOfThePreviousRemote_WhenValidated_ThenThereIsNoError()
    {
        // Arrange
        var command = VaultCommands.Create(Guid.NewGuid(),
            x => x.FormerDevices = [VaultCommands.FormerDevice(), VaultCommands.FormerDevice(name: null, kind: "Agent")]);

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Empty(errors);
    }

    public static TheoryData<string> FormerDevicesNotCarried() => ["id", "kind", "name", "key"];

    [UnitTheory]
    [MemberData(nameof(FormerDevicesNotCarried))]
    public void GivenAFormerDeviceThatIsNotOneMosaicCarries_WhenValidated_ThenItIsRefused(string how)
    {
        // Arrange
        var device = VaultCommands.FormerDevice();
        switch (how)
        {
            case "id":
                device.Id = "not-a-uuid";
                break;
            case "kind":
                device.Kind = "Phone";
                break;
            case "name":
                device.Name = new string('a', 101);
                break;
            default:
                device.SigningPublicKey = VaultCommands.Bytes(31, 4);
                break;
        }

        var command = VaultCommands.Create(Guid.NewGuid(), x => x.FormerDevices = [device]);

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.FormerDeviceInvalid], errors);
    }

    [UnitFact]
    public void GivenTwoFormerDevicesWithOneIdentifier_WhenValidated_ThenItIsRefused()
    {
        // Arrange
        var id = Guid.NewGuid();
        var command = VaultCommands.Create(Guid.NewGuid(),
            x => x.FormerDevices = [VaultCommands.FormerDevice(id), VaultCommands.FormerDevice(id)]);

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.FormerDeviceRepeated], errors);
    }

    [UnitFact]
    public void GivenMoreFormerDevicesThanAVaultIsCreatedWith_WhenValidated_ThenItIsRefused()
    {
        // Arrange
        var command = VaultCommands.Create(Guid.NewGuid(), x => x.FormerDevices =
            [.. Enumerable.Range(0, FormerDeviceKey.MaximumCount + 1).Select(_ => VaultCommands.FormerDevice())]);

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.TooManyFormerDevices], errors);
    }
}
