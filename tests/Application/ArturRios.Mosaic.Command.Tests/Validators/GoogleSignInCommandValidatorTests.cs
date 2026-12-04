using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Validators;

public class GoogleSignInCommandValidatorTests
{
    private static readonly GoogleSignInCommandValidator s_validator = new();

    private static List<string> ErrorsOf(GoogleSignInCommand command) =>
        [.. s_validator.Validate(command).Errors.Select(error => error.ErrorMessage)];

    [UnitFact]
    public void GivenEveryFieldValid_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Google());

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public void GivenNeitherANonceNorAnInvitationCode_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Google(x =>
        {
            x.Nonce = null;
            x.InvitationCode = "  ";
        }));

        // Assert
        Assert.Empty(errors);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GivenNoGoogleToken_WhenValidated_ThenTheGoogleSignInFailed(string? token)
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Google(x => x.IdToken = token));

        // Assert
        Assert.Equal([IdentityMessages.GoogleSignInFailed], errors);
    }

    [UnitTheory]
    [InlineData(GoogleSignInCommandValidator.MaximumIdTokenLength, true)]
    [InlineData(GoogleSignInCommandValidator.MaximumIdTokenLength + 1, false)]
    public void GivenAGoogleTokenOfSomeLength_WhenValidated_ThenOnlyOneThatCouldBeGooglesIsAccepted(int length,
        bool accepted)
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Google(x => x.IdToken = new string('a', length)));

        // Assert
        Assert.Equal(accepted, errors.Count == 0);
        Assert.True(accepted || errors.SequenceEqual([IdentityMessages.GoogleSignInFailed]));
    }

    [UnitFact]
    public void GivenANonceLongerThanAnAppMakes_WhenValidated_ThenTheGoogleSignInFailed()
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Google(x =>
            x.Nonce = new string('n', GoogleSignInCommandValidator.MaximumNonceLength + 1)));

        // Assert
        Assert.Equal([IdentityMessages.GoogleSignInFailed], errors);
    }

    [UnitFact]
    public void GivenAnInvitationCodeLongerThanHeimdallMakes_WhenValidated_ThenItCannotBeUsed()
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Google(x =>
            x.InvitationCode = new string('C', RegisterCommandValidator.MaximumCodeLength + 1)));

        // Assert
        Assert.Equal([IdentityMessages.InviteOnly], errors);
    }

    [UnitFact]
    public void GivenNoDevice_WhenValidated_ThenTheDeviceIsRequired()
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Google(x => x.Device = null));

        // Assert
        Assert.Equal([IdentityMessages.DeviceRequired], errors);
    }

    [UnitFact]
    public void GivenADeviceWithBrokenFields_WhenValidated_ThenTheDevicesErrorsAreNamed()
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Google(device: x => x.Client = "Agent"));

        // Assert
        Assert.Equal([IdentityMessages.DeviceClientInvalid], errors);
    }
}
