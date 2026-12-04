using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Validators;

public class PasswordRecoveryCommandValidatorTests
{
    private static readonly PasswordRecoveryCommandValidator s_validator = new();

    private static List<string> ErrorsOf(string? email) =>
        [.. s_validator.Validate(new PasswordRecoveryCommand { Email = email }).Errors.Select(error => error.ErrorMessage)];

    [UnitTheory]
    [InlineData("ada@example.com")]
    [InlineData(" ada@example.com ")]
    public void GivenADeliverableEmail_WhenValidated_ThenThereIsNoError(string email)
    {
        // Act
        var errors = ErrorsOf(email);

        // Assert
        Assert.Empty(errors);
    }

    [UnitTheory]
    [InlineData(null, IdentityMessages.EmailRequired)]
    [InlineData("", IdentityMessages.EmailRequired)]
    [InlineData("ada", IdentityMessages.EmailInvalid)]
    [InlineData("ada@localhost", IdentityMessages.EmailInvalid)]
    [InlineData("Ada Lovelace <ada@example.com>", IdentityMessages.EmailInvalid)]
    public void GivenAMissingOrMalformedEmail_WhenValidated_ThenItIsNamed(string? email, string expected)
    {
        // Act
        var errors = ErrorsOf(email);

        // Assert
        Assert.Equal([expected], errors);
    }

    [UnitFact]
    public void GivenAnEmailLongerThanHeimdallAllows_WhenValidated_ThenItIsTooLong()
    {
        // Act
        var errors = ErrorsOf(new string('a', RegisterCommandValidator.MaximumEmailLength) + "@example.com");

        // Assert
        Assert.Equal([IdentityMessages.EmailTooLong], errors);
    }
}
