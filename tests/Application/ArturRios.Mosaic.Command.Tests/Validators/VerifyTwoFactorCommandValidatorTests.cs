using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Validators;

public class VerifyTwoFactorCommandValidatorTests
{
    private static readonly VerifyTwoFactorCommandValidator s_validator = new();

    private static List<string> ErrorsOf(VerifyTwoFactorCommand command) =>
        [.. s_validator.Validate(command).Errors.Select(error => error.ErrorMessage)];

    [UnitFact]
    public void GivenAChallengeACodeAndADevice_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Verify());

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public void GivenARecoveryCodeInsteadOfACode_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Verify(x =>
        {
            x.Code = null;
            x.RecoveryCode = SignInCommands.RecoveryCode;
        }));

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public void GivenNothingAtAll_WhenValidated_ThenTheChallengeTheCodeAndTheDeviceAreNamed()
    {
        // Act
        var errors = ErrorsOf(new VerifyTwoFactorCommand());

        // Assert
        Assert.Equal([IdentityMessages.ChallengeExpired, IdentityMessages.CodeRequired, IdentityMessages.DeviceRequired],
            errors);
    }

    [UnitFact]
    public void GivenBothACodeAndARecoveryCode_WhenValidated_ThenOnlyOneIsAskedFor()
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Verify(x => x.RecoveryCode = SignInCommands.RecoveryCode));

        // Assert
        Assert.Equal([IdentityMessages.CodeRequired], errors);
    }

    [UnitTheory]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void GivenACodeOfSomeLength_WhenValidated_ThenAtMost64CharactersArePassedOn(int length, bool accepted)
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Verify(x => x.Code = new string('1', length)));

        // Assert
        Assert.Equal(accepted ? [] : [IdentityMessages.CodeWrong], errors);
    }

    [UnitTheory]
    [InlineData(VerifyTwoFactorCommandValidator.MaximumChallengeLength, true)]
    [InlineData(VerifyTwoFactorCommandValidator.MaximumChallengeLength + 1, false)]
    public void GivenAChallengeOfSomeLength_WhenValidated_ThenAnOversizedOneHasExpired(int length, bool accepted)
    {
        // Act
        var errors = ErrorsOf(SignInCommands.Verify(x => x.ChallengeToken = new string('c', length)));

        // Assert
        Assert.Equal(accepted ? [] : [IdentityMessages.ChallengeExpired], errors);
    }
}
