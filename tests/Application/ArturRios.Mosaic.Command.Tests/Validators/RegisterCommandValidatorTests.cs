using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Validators;

public class RegisterCommandValidatorTests
{
    private static readonly RegisterCommandValidator s_validator = new();

    private static List<string> ErrorsOf(Input.RegisterCommand command) =>
        [.. s_validator.Validate(command).Errors.Select(error => error.ErrorMessage)];

    [UnitFact]
    public void GivenEveryFieldValid_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid());

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public void GivenNothingAtAll_WhenValidated_ThenEveryRequiredFieldIsNamedInMosaicsWords()
    {
        // Act
        var errors = ErrorsOf(new Input.RegisterCommand());

        // Assert
        Assert.Equal(
        [
            IdentityMessages.InvitationUnusable,
            IdentityMessages.NameRequired,
            IdentityMessages.EmailRequired,
            IdentityMessages.PasswordRequired,
            IdentityMessages.DeviceRequired
        ], errors);
    }

    [UnitTheory]
    [InlineData("   ", IdentityMessages.NameRequired)]
    [InlineData(null, IdentityMessages.NameRequired)]
    public void GivenABlankName_WhenValidated_ThenItIsRequired(string? name, string expected)
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(command => command.Name = name));

        // Assert
        Assert.Equal([expected], errors);
    }

    [UnitTheory]
    [InlineData(200, true)]
    [InlineData(201, false)]
    public void GivenANameOfSomeLength_WhenValidated_ThenAtMost200CharactersAreAccepted(int length, bool accepted)
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(command => command.Name = new string('a', length)));

        // Assert
        Assert.Equal(accepted ? [] : [IdentityMessages.NameTooLong], errors);
    }

    [UnitTheory]
    [InlineData("ada")]
    [InlineData("ada@")]
    [InlineData("@example.com")]
    [InlineData("ada@example")]
    [InlineData("ada@example.com.")]
    [InlineData("ada@[127.0.0.1]")]
    [InlineData("\"ada\"@example.com")]
    [InlineData("Ada <ada@example.com>")]
    [InlineData("ada@exa mple.com")]
    public void GivenAnAddressHeimdallWouldRefuse_WhenValidated_ThenItIsNotValid(string email)
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(command => command.Email = email));

        // Assert
        Assert.Equal([IdentityMessages.EmailInvalid], errors);
    }

    [UnitTheory]
    [InlineData("ada@example.com")]
    [InlineData("ada.lovelace+mosaic@mail.example.co.uk")]
    [InlineData("  ada@example.com  ")]
    public void GivenADeliverableAddress_WhenValidated_ThenItIsAccepted(string email)
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(command => command.Email = email));

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public void GivenAnAddressOver256Characters_WhenValidated_ThenItIsTooLong()
    {
        // Arrange
        var email = $"{new string('a', 64)}@{new string('b', 63)}.{new string('c', 63)}.{new string('d', 63)}.com";

        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(command => command.Email = email));

        // Assert
        Assert.Contains(IdentityMessages.EmailTooLong, errors);
    }

    [UnitTheory]
    [InlineData("", IdentityMessages.PasswordRequired)]
    [InlineData("1234567", IdentityMessages.PasswordTooShort)]
    public void GivenAPasswordHeimdallWouldRefuse_WhenValidated_ThenItIsNamed(string password, string expected)
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(command => command.Password = password));

        // Assert
        Assert.Equal([expected], errors);
    }

    [UnitFact]
    public void GivenAPasswordOfEightSpaces_WhenValidated_ThenItIsAcceptedAsHeimdallAcceptsIt()
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(command => command.Password = "        "));

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public void GivenACodeLongerThanAnyInvitation_WhenValidated_ThenTheInvitationCannotBeUsed()
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(command => command.InvitationCode = new string('A', 65)));

        // Assert
        Assert.Equal([IdentityMessages.InvitationUnusable], errors);
    }

    [UnitTheory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("n", true)]
    public void GivenADeviceNameThatMayBeLeftOut_WhenValidated_ThenItIsAccepted(string? name, bool accepted)
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(device: device => device.Name = name));

        // Assert
        Assert.Equal(accepted, errors.Count == 0);
    }

    [UnitFact]
    public void GivenADeviceNameOver100Characters_WhenValidated_ThenItIsTooLong()
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(device: device => device.Name = new string('n', 101)));

        // Assert
        Assert.Equal([IdentityMessages.DeviceNameTooLong], errors);
    }

    [UnitTheory]
    [InlineData("Android")]
    [InlineData("Linux")]
    [InlineData("Windows")]
    [InlineData("Web")]
    public void GivenEachPlatform_WhenValidated_ThenItIsAccepted(string platform)
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(device: device => device.Platform = platform));

        // Assert
        Assert.Empty(errors);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("macOS")]
    [InlineData("linux")]
    [InlineData("1")]
    public void GivenAPlatformMosaicDoesNotRunOn_WhenValidated_ThenItIsNotValid(string? platform)
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(device: device => device.Platform = platform));

        // Assert
        Assert.Equal([IdentityMessages.DevicePlatformInvalid], errors);
    }

    [UnitTheory]
    [InlineData("App", true)]
    [InlineData("Cli", true)]
    [InlineData(null, false)]
    [InlineData("Browser", false)]
    [InlineData("2", false)]
    public void GivenAClient_WhenValidated_ThenOnlyTheAppAndTheCliAreAccepted(string? client, bool accepted)
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(device: device => device.Client = client));

        // Assert
        Assert.Equal(accepted ? [] : [IdentityMessages.DeviceClientInvalid], errors);
    }

    public static TheoryData<string?> BadKeys() =>
    [
        null!,
        "",
        "not base64!",
        Convert.ToBase64String(new byte[31]),
        Convert.ToBase64String(new byte[33])
    ];

    [UnitTheory]
    [MemberData(nameof(BadKeys))]
    public void GivenAnEncryptionKeyThatIsNot32BytesOfBase64_WhenValidated_ThenItIsNotValid(string? key)
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(device: device => device.EncryptionPublicKey = key));

        // Assert
        Assert.Equal([IdentityMessages.EncryptionKeyInvalid], errors);
    }

    [UnitTheory]
    [MemberData(nameof(BadKeys))]
    public void GivenASigningKeyThatIsNot32BytesOfBase64_WhenValidated_ThenItIsNotValid(string? key)
    {
        // Act
        var errors = ErrorsOf(RegisterCommands.Valid(device: device => device.SigningPublicKey = key));

        // Assert
        Assert.Equal([IdentityMessages.SigningKeyInvalid], errors);
    }
}
