using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Pairings;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Validators;

public class PairingCommandValidatorTests
{
    private static readonly string s_key = Convert.ToBase64String(new byte[32]);

    private static RegisterDeviceInput Device() => new()
    {
        Name = "Phone",
        Platform = "Android",
        Client = "App",
        EncryptionPublicKey = s_key,
        SigningPublicKey = s_key
    };

    private static List<string> ErrorsOf(OpenPairingCommand command) =>
        [.. new OpenPairingCommandValidator().Validate(command).Errors.Select(error => error.ErrorMessage)];

    private static List<string> ErrorsOf(RequestPairingCommand command) =>
        [.. new RequestPairingCommandValidator().Validate(command).Errors.Select(error => error.ErrorMessage)];

    private static List<string> ErrorsOf(ApprovePairingCommand command) =>
        [.. new ApprovePairingCommandValidator().Validate(command).Errors.Select(error => error.ErrorMessage)];

    [UnitFact]
    public void GivenAFullDeviceWithoutProjectsOrAnAgentWithDistinctProjects_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var full = ErrorsOf(new OpenPairingCommand { DeviceKind = "Full" });
        var agent = ErrorsOf(new OpenPairingCommand
        {
            DeviceKind = "Agent",
            ContentKeyIds = [Guid.NewGuid().ToString(), Guid.NewGuid().ToString()]
        });

        // Assert
        Assert.Empty(full);
        Assert.Empty(agent);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("full")]
    [InlineData("Robot")]
    [InlineData("1")]
    public void GivenAKindThatIsNotOne_WhenValidated_ThenTheKindIsRefused(string? kind)
    {
        // Act
        var errors = ErrorsOf(new OpenPairingCommand { DeviceKind = kind });

        // Assert
        Assert.Equal([PairingMessages.DeviceKindInvalid], errors);
    }

    [UnitFact]
    public void GivenAnAgentWithoutTooManyOrRepeatedProjects_WhenValidated_ThenEachIsRefused()
    {
        // Arrange
        var id = Guid.NewGuid().ToString();

        // Act
        var none = ErrorsOf(new OpenPairingCommand { DeviceKind = "Agent" });
        var tooMany = ErrorsOf(new OpenPairingCommand
        {
            DeviceKind = "Agent",
            ContentKeyIds = [.. Enumerable.Range(0, 1001).Select(_ => Guid.NewGuid().ToString())]
        });
        var repeated = ErrorsOf(new OpenPairingCommand { DeviceKind = "Agent", ContentKeyIds = [id, id] });
        var notAnId = ErrorsOf(new OpenPairingCommand { DeviceKind = "Agent", ContentKeyIds = ["project"] });

        // Assert
        Assert.Equal([PairingMessages.ProjectsRequired], none);
        Assert.Equal([PairingMessages.TooManyProjects], tooMany);
        Assert.Equal([PairingMessages.ProjectUnknown], repeated);
        Assert.Equal([PairingMessages.ProjectUnknown], notAnId);
    }

    [UnitFact]
    public void GivenACodeOrAPairingAndItsSecret_WhenARequestIsValidated_ThenThereIsNoError()
    {
        // Act
        var byCode = ErrorsOf(new RequestPairingCommand { Code = "7kqm-4wxd", Device = Device() });
        var bySecret = ErrorsOf(new RequestPairingCommand
        {
            PairingId = Guid.NewGuid().ToString(),
            Secret = PairingTokens.New(),
            Device = Device()
        });

        // Assert
        Assert.Empty(byCode);
        Assert.Empty(bySecret);
    }

    [UnitFact]
    public void GivenBothACodeAndASecretOrNeither_WhenARequestIsValidated_ThenItAsksForOne()
    {
        // Act
        var both = ErrorsOf(new RequestPairingCommand
        {
            Code = "7KQM4WXD",
            PairingId = Guid.NewGuid().ToString(),
            Secret = "s",
            Device = Device()
        });
        var neither = ErrorsOf(new RequestPairingCommand { Device = Device() });
        var noSecret = ErrorsOf(new RequestPairingCommand { PairingId = Guid.NewGuid().ToString(), Device = Device() });
        var badId = ErrorsOf(new RequestPairingCommand { PairingId = "pairing", Secret = "s", Device = Device() });

        // Assert
        Assert.Equal([PairingMessages.PairingSecretRequired], both);
        Assert.Equal([PairingMessages.PairingSecretRequired], neither);
        Assert.Equal([PairingMessages.PairingSecretRequired], noSecret);
        Assert.Equal([PairingMessages.PairingSecretRequired], badId);
    }

    [UnitFact]
    public void GivenAMalformedCodeOrNoDevice_WhenARequestIsValidated_ThenEachIsRefused()
    {
        // Act
        var malformed = ErrorsOf(new RequestPairingCommand { Code = "7KQM-4WX0", Device = Device() });
        var noDevice = ErrorsOf(new RequestPairingCommand { Code = "7KQM-4WXD" });

        // Assert
        Assert.Equal([PairingMessages.PairingCodeInvalid], malformed);
        Assert.Equal([IdentityMessages.DeviceRequired], noDevice);
    }

    [UnitFact]
    public void GivenADeclineOrAnApprovalWithSealedKeys_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var decline = ErrorsOf(new ApprovePairingCommand { Approved = false });
        var approval = ErrorsOf(new ApprovePairingCommand
        {
            Approved = true,
            SealedKeys =
            [
                new SealedKeyInput { SealedKey = Convert.ToBase64String(new byte[SealedKey.MinimumLength]) },
                new SealedKeyInput
                {
                    ContentKeyId = Guid.NewGuid().ToString(),
                    SealedKey = Convert.ToBase64String(new byte[SealedKey.MaximumLength])
                }
            ]
        });

        // Assert
        Assert.Empty(decline);
        Assert.Empty(approval);
    }

    [UnitTheory]
    [InlineData(null, "AAAA")]
    [InlineData("not-an-id", "valid")]
    [InlineData(null, "not base64!")]
    [InlineData(null, "")]
    public void GivenASealedKeyThatIsNotOne_WhenAnApprovalIsValidated_ThenTheSealedKeysAreRefused(string? contentKeyId,
        string sealedKey)
    {
        // Arrange
        var valid = Convert.ToBase64String(new byte[SealedKey.MinimumLength]);

        // Act
        var errors = ErrorsOf(new ApprovePairingCommand
        {
            Approved = true,
            SealedKeys = [new SealedKeyInput { ContentKeyId = contentKeyId, SealedKey = sealedKey == "valid" ? valid : sealedKey }]
        });

        // Assert
        Assert.Equal([PairingMessages.SealedKeysInvalid], errors);
    }

    [UnitFact]
    public void GivenAnApprovalWithoutSealedKeys_WhenValidated_ThenTheSealedKeysAreRefused()
    {
        // Act
        var none = ErrorsOf(new ApprovePairingCommand { Approved = true });
        var empty = ErrorsOf(new ApprovePairingCommand { Approved = true, SealedKeys = [] });

        // Assert
        Assert.Equal([PairingMessages.SealedKeysInvalid], none);
        Assert.Equal([PairingMessages.SealedKeysInvalid], empty);
    }

    [UnitFact]
    public void GivenTooLongASealedKeyOrNoAnswer_WhenAnApprovalIsValidated_ThenEachIsRefused()
    {
        // Act
        var tooLong = ErrorsOf(new ApprovePairingCommand
        {
            Approved = true,
            SealedKeys = [new SealedKeyInput { SealedKey = Convert.ToBase64String(new byte[SealedKey.MaximumLength + 1]) }]
        });
        var noAnswer = ErrorsOf(new ApprovePairingCommand());
        var nullKey = ApprovePairingCommandValidator.TryRead(null, out _);

        // Assert
        Assert.Equal([PairingMessages.SealedKeysInvalid], tooLong);
        Assert.Equal([PairingMessages.ApprovalRequired], noAnswer);
        Assert.False(nullKey);
    }
}
