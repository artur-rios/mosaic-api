using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Shared.Messages;
using FluentValidation;

namespace ArturRios.Mosaic.Command.Validators;

/// <summary>
///     The fields of a sign-in (UC-02 step 1), held to the shape Heimdall takes a sign-in in, so a malformed one is
///     answered in Mosaic's words without asking it; and the device's. The password's length is not checked: it is
///     the identity's existing password, and only Heimdall judges it.
/// </summary>
public class SignInCommandValidator : AbstractValidator<SignInCommand>
{
    public SignInCommandValidator()
    {
        RuleFor(x => x.Email)
            .Cascade(CascadeMode.Stop)
            .Must(email => !string.IsNullOrWhiteSpace(email)).WithMessage(IdentityMessages.EmailRequired)
            .Must(email => email!.Trim().Length <= RegisterCommandValidator.MaximumEmailLength)
            .WithMessage(IdentityMessages.EmailTooLong)
            .Must(email => RegisterCommandValidator.IsDeliverable(email!.Trim())).WithMessage(IdentityMessages.EmailInvalid);

        RuleFor(x => x.Password)
            .Must(password => !string.IsNullOrEmpty(password)).WithMessage(IdentityMessages.PasswordRequired);

        RuleFor(x => x.Device)
            .NotNull().WithMessage(IdentityMessages.DeviceRequired)
            .SetValidator(new RegisterDeviceInputValidator()!);
    }
}

/// <summary>
///     The answer to a challenge (UC-02 AF-01): the challenge, exactly one of a code and a recovery code, and the
///     device. A challenge that is missing or too long to be Heimdall's has expired as far as the Visitor can tell.
/// </summary>
public class VerifyTwoFactorCommandValidator : AbstractValidator<VerifyTwoFactorCommand>
{
    /// <summary>The longest challenge passed on: Heimdall's challenge tokens are well under a kilobyte.</summary>
    public const int MaximumChallengeLength = 4096;

    /// <summary>The longest code passed on: an app or email code has 6 digits, a recovery code 19 characters.</summary>
    public const int MaximumCodeLength = 64;

    public VerifyTwoFactorCommandValidator()
    {
        RuleFor(x => x.ChallengeToken)
            .Must(IsChallenge).WithMessage(IdentityMessages.ChallengeExpired);

        RuleFor(x => x)
            .Cascade(CascadeMode.Stop)
            .Must(x => string.IsNullOrWhiteSpace(x.Code) != string.IsNullOrWhiteSpace(x.RecoveryCode))
            .WithMessage(IdentityMessages.CodeRequired)
            .Must(x => (string.IsNullOrWhiteSpace(x.Code) ? x.RecoveryCode : x.Code)!.Trim().Length <= MaximumCodeLength)
            .WithMessage(IdentityMessages.CodeWrong);

        RuleFor(x => x.Device)
            .NotNull().WithMessage(IdentityMessages.DeviceRequired)
            .SetValidator(new RegisterDeviceInputValidator()!);
    }

    /// <summary>Whether <paramref name="challenge" /> could be a challenge Heimdall issued.</summary>
    public static bool IsChallenge(string? challenge) =>
        challenge?.Trim() is { Length: > 0 and <= MaximumChallengeLength };
}
