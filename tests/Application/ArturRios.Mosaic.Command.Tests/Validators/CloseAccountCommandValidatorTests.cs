using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Validators;

public class CloseAccountCommandValidatorTests
{
    private static readonly CloseAccountCommandValidator s_validator = new();

    private static List<string> ErrorsOf(CloseAccountCommand command) =>
        [.. s_validator.Validate(command).Errors.Select(error => error.ErrorMessage)];

    [UnitFact]
    public void GivenAPassword_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var errors = ErrorsOf(new CloseAccountCommand { Password = SignInCommands.Password });

        // Assert
        Assert.Empty(errors);
    }

    [UnitTheory]
    [InlineData(SignInCommands.Code, null)]
    [InlineData(null, SignInCommands.RecoveryCode)]
    public void GivenAChallengeWithACodeOrARecoveryCode_WhenValidated_ThenThereIsNoError(string? code,
        string? recoveryCode)
    {
        // Act
        var errors = ErrorsOf(new CloseAccountCommand
        {
            ChallengeToken = SignInCommands.ChallengeToken,
            Code = code,
            RecoveryCode = recoveryCode
        });

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public void GivenAGoogleIdTokenAndItsNonce_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var errors = ErrorsOf(new CloseAccountCommand
        {
            IdToken = SignInCommands.GoogleIdToken(),
            Nonce = SignInCommands.Nonce
        });

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public void GivenNoReauthenticationAtAll_WhenValidated_ThenItIsAskedFor()
    {
        // Act
        var errors = ErrorsOf(new CloseAccountCommand { Password = "", ChallengeToken = "  ", IdToken = " " });

        // Assert
        Assert.Equal([AccountMessages.ReauthenticationRequired], errors);
    }

    [UnitFact]
    public void GivenAPasswordAndAGoogleIdToken_WhenValidated_ThenOnlyOneIsAskedFor()
    {
        // Act
        var errors = ErrorsOf(new CloseAccountCommand
        {
            Password = SignInCommands.Password,
            IdToken = SignInCommands.GoogleIdToken()
        });

        // Assert
        Assert.Equal([AccountMessages.ReauthenticationRequired], errors);
    }

    [UnitFact]
    public void GivenAPasswordAndAChallenge_WhenValidated_ThenOnlyOneIsAskedFor()
    {
        // Act
        var errors = ErrorsOf(new CloseAccountCommand
        {
            Password = SignInCommands.Password,
            ChallengeToken = SignInCommands.ChallengeToken,
            Code = SignInCommands.Code
        });

        // Assert
        Assert.Equal([AccountMessages.ReauthenticationRequired], errors);
    }

    [UnitTheory]
    [InlineData(null, null)]
    [InlineData(SignInCommands.Code, SignInCommands.RecoveryCode)]
    public void GivenAChallengeWithoutExactlyOneCode_WhenValidated_ThenTheCodeIsAskedFor(string? code,
        string? recoveryCode)
    {
        // Act
        var errors = ErrorsOf(new CloseAccountCommand
        {
            ChallengeToken = SignInCommands.ChallengeToken,
            Code = code,
            RecoveryCode = recoveryCode
        });

        // Assert
        Assert.Equal([AccountMessages.CloseCodeRequired], errors);
    }

    [UnitFact]
    public void GivenACodeTooLongToBeOne_WhenValidated_ThenItIsWrong()
    {
        // Act
        var errors = ErrorsOf(new CloseAccountCommand
        {
            ChallengeToken = SignInCommands.ChallengeToken,
            Code = new string('1', VerifyTwoFactorCommandValidator.MaximumCodeLength + 1)
        });

        // Assert
        Assert.Equal([AccountMessages.CloseCodeWrong], errors);
    }

    [UnitFact]
    public void GivenAChallengeTooLongToBeHeimdalls_WhenValidated_ThenItHasExpired()
    {
        // Act
        var errors = ErrorsOf(new CloseAccountCommand
        {
            ChallengeToken = new string('c', VerifyTwoFactorCommandValidator.MaximumChallengeLength + 1),
            Code = SignInCommands.Code
        });

        // Assert
        Assert.Equal([AccountMessages.CloseChallengeExpired], errors);
    }

    [UnitTheory]
    [InlineData(GoogleSignInCommandValidator.MaximumIdTokenLength + 1, 1)]
    [InlineData(10, GoogleSignInCommandValidator.MaximumNonceLength + 1)]
    public void GivenAGoogleIdTokenOrNonceTooLongToBeGoogles_WhenValidated_ThenGoogleSignInFailed(int tokenLength,
        int nonceLength)
    {
        // Act
        var errors = ErrorsOf(new CloseAccountCommand
        {
            IdToken = new string('t', tokenLength),
            Nonce = new string('n', nonceLength)
        });

        // Assert
        Assert.Equal([AccountMessages.CloseGoogleFailed], errors);
    }
}
