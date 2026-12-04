using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Shared.Messages;
using FluentValidation;

namespace ArturRios.Mosaic.Command.Validators;

/// <summary>
///     The email of a password-reset request (UC-04 step 1), held to the shape Heimdall takes an address in, so a
///     malformed one is answered in Mosaic's words without asking it. The answer depends on what was typed alone, never
///     on whether anyone has the address (FR-AC-06).
/// </summary>
public class PasswordRecoveryCommandValidator : AbstractValidator<PasswordRecoveryCommand>
{
    public PasswordRecoveryCommandValidator()
    {
        RuleFor(x => x.Email)
            .Cascade(CascadeMode.Stop)
            .Must(email => !string.IsNullOrWhiteSpace(email)).WithMessage(IdentityMessages.EmailRequired)
            .Must(email => email!.Trim().Length <= RegisterCommandValidator.MaximumEmailLength)
            .WithMessage(IdentityMessages.EmailTooLong)
            .Must(email => RegisterCommandValidator.IsDeliverable(email!.Trim())).WithMessage(IdentityMessages.EmailInvalid);
    }
}
