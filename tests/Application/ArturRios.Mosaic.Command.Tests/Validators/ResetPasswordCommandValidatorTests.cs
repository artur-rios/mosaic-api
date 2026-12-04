using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Validators;

public class ResetPasswordCommandValidatorTests
{
    private static readonly ResetPasswordCommandValidator s_validator = new();

    private static List<string> ErrorsOf(string? token, string? password) =>
        [.. s_validator.Validate(new ResetPasswordCommand { Token = token, NewPassword = password })
            .Errors.Select(error => error.ErrorMessage)];

    [UnitFact]
    public void GivenATokenAndAPasswordOfEightCharacters_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var errors = ErrorsOf("a-token", "12345678");

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public void GivenATokenOfTheLongestLength_WhenValidated_ThenItIsAccepted()
    {
        // Act
        var errors = ErrorsOf(new string('t', ResetPasswordCommandValidator.MaximumTokenLength), "12345678");

        // Assert
        Assert.Empty(errors);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void GivenNoToken_WhenValidated_ThenOnlyTheLinkIsSaidToNoLongerWork(string? token)
    {
        // Act
        var errors = ErrorsOf(token, "short");

        // Assert
        Assert.Equal([IdentityMessages.ResetLinkUnusable], errors);
    }

    [UnitTheory]
    [InlineData(null, IdentityMessages.PasswordRequired)]
    [InlineData("", IdentityMessages.PasswordRequired)]
    [InlineData("1234567", IdentityMessages.PasswordTooShort)]
    public void GivenANewPasswordBelowTheRules_WhenValidated_ThenItIsNamed(string? password, string expected)
    {
        // Act
        var errors = ErrorsOf("a-token", password);

        // Assert
        Assert.Equal([expected], errors);
    }

    [UnitFact]
    public void GivenANewPasswordOfSpacesOnly_WhenValidated_ThenItIsRequiredAsHeimdallSays()
    {
        // Act
        var errors = ErrorsOf("a-token", "        ");

        // Assert
        Assert.Equal([IdentityMessages.PasswordRequired], errors);
    }
}
