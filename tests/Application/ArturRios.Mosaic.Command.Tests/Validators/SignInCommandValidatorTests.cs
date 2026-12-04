using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Validators;

public class SignInCommandValidatorTests
{
    private static readonly SignInCommandValidator s_validator = new();

    private static List<string> ErrorsOf(SignInCommand command) =>
        [.. s_validator.Validate(command).Errors.Select(error => error.ErrorMessage)];

    [UnitFact]
    public void GivenEveryFieldValid_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Valid());

        // Assert
        Assert.Empty(errors);
    }

    [UnitTheory]
    [InlineData(null, IdentityMessages.EmailRequired)]
    [InlineData("  ", IdentityMessages.EmailRequired)]
    [InlineData("ada", IdentityMessages.EmailInvalid)]
    [InlineData("Ada Lovelace <ada@example.com>", IdentityMessages.EmailInvalid)]
    public void GivenAMissingOrMalformedEmail_WhenValidated_ThenItIsNamed(string? email, string expected)
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Valid(x => x.Email = email));

        // Assert
        Assert.Equal([expected], errors);
    }

    [UnitTheory]
    [InlineData(256, true)]
    [InlineData(257, false)]
    public void GivenAnEmailOfSomeLength_WhenValidated_ThenAtMost256CharactersAreAccepted(int length, bool accepted)
    {
        // Arrange
        var email = new string('a', length - "@example.com".Length) + "@example.com";

        // Act
        var errors = ErrorsOf(SignInCommands.Valid(x => x.Email = email));

        // Assert
        Assert.Equal(accepted, errors.Count == 0);
        Assert.True(accepted || errors.SequenceEqual([IdentityMessages.EmailTooLong]));
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("")]
    public void GivenNoPassword_WhenValidated_ThenItIsRequired(string? password)
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Valid(x => x.Password = password));

        // Assert
        Assert.Equal([IdentityMessages.PasswordRequired], errors);
    }

    [UnitFact]
    public void GivenAShortPassword_WhenValidated_ThenItIsAcceptedForHeimdallToJudge()
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Valid(x => x.Password = "short"));

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public void GivenADeviceWithBrokenFields_WhenValidated_ThenTheDevicesErrorsAreNamed()
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Valid(device: x =>
        {
            x.Platform = "iOS";
            x.SigningPublicKey = "not base64";
        }));

        // Assert
        Assert.Equal([IdentityMessages.DevicePlatformInvalid, IdentityMessages.SigningKeyInvalid], errors);
    }
}
