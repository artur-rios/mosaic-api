using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Shared.Messages;
using FluentValidation;

namespace ArturRios.Mosaic.Command.Validators;

/// <summary>
///     The fields of a Google sign-in (UC-03 step 2), held to what Google and Heimdall make, so one that cannot be
///     theirs is answered without asking Heimdall: a token that is missing or too long to be Google's failed (AF-02),
///     and a code too long to be Heimdall's is no invitation (AF-01). The nonce and the code are optional.
/// </summary>
public class GoogleSignInCommandValidator : AbstractValidator<GoogleSignInCommand>
{
    /// <summary>The longest token passed on: Google's ID tokens are one to two kilobytes.</summary>
    public const int MaximumIdTokenLength = 8192;

    /// <summary>The longest nonce passed on: the app's are 43 characters.</summary>
    public const int MaximumNonceLength = 256;

    public GoogleSignInCommandValidator()
    {
        RuleFor(x => x.IdToken)
            .Must(token => token?.Trim() is { Length: > 0 and <= MaximumIdTokenLength })
            .WithMessage(IdentityMessages.GoogleSignInFailed);

        RuleFor(x => x.Nonce)
            .Must(nonce => nonce is null || nonce.Trim().Length <= MaximumNonceLength)
            .WithMessage(IdentityMessages.GoogleSignInFailed);

        RuleFor(x => x.InvitationCode)
            .Must(code => code is null || code.Trim().Length <= RegisterCommandValidator.MaximumCodeLength)
            .WithMessage(IdentityMessages.InviteOnly);

        RuleFor(x => x.Device)
            .NotNull().WithMessage(IdentityMessages.DeviceRequired)
            .SetValidator(new RegisterDeviceInputValidator()!);
    }
}
