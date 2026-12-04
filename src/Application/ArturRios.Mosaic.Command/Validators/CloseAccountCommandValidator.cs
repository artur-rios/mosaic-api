using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Shared.Messages;
using FluentValidation;

namespace ArturRios.Mosaic.Command.Validators;

/// <summary>
///     The re-authentication of a closure (UC-08 step 2): exactly one of a password, a challenge's answer and a Google ID
///     token, each held to the shape the sign-ins hold it to (UC-02, UC-03), so one that cannot be Heimdall's or Google's
///     is answered without asking Heimdall, and nothing is deleted.
/// </summary>
public class CloseAccountCommandValidator : AbstractValidator<CloseAccountCommand>
{
    public CloseAccountCommandValidator()
    {
        RuleFor(x => x)
            .Must(x => MethodsOf(x) == 1).WithMessage(AccountMessages.ReauthenticationRequired);

        When(x => MethodsOf(x) == 1 && IsGiven(x.ChallengeToken), () =>
        {
            RuleFor(x => x.ChallengeToken)
                .Must(VerifyTwoFactorCommandValidator.IsChallenge).WithMessage(AccountMessages.CloseChallengeExpired);

            RuleFor(x => x)
                .Cascade(CascadeMode.Stop)
                .Must(x => IsGiven(x.Code) != IsGiven(x.RecoveryCode)).WithMessage(AccountMessages.CloseCodeRequired)
                .Must(x => (IsGiven(x.Code) ? x.Code : x.RecoveryCode)!.Trim().Length
                           <= VerifyTwoFactorCommandValidator.MaximumCodeLength)
                .WithMessage(AccountMessages.CloseCodeWrong);
        });

        When(x => MethodsOf(x) == 1 && IsGiven(x.IdToken), () =>
        {
            RuleFor(x => x.IdToken)
                .Must(token => token!.Trim().Length <= GoogleSignInCommandValidator.MaximumIdTokenLength)
                .WithMessage(AccountMessages.CloseGoogleFailed);

            RuleFor(x => x.Nonce)
                .Must(nonce => nonce is null || nonce.Trim().Length <= GoogleSignInCommandValidator.MaximumNonceLength)
                .WithMessage(AccountMessages.CloseGoogleFailed);
        });
    }

    /// <summary>How many ways of re-authenticating <paramref name="command" /> holds; exactly one is accepted.</summary>
    public static int MethodsOf(CloseAccountCommand command) =>
        (string.IsNullOrEmpty(command.Password) ? 0 : 1)
        + (IsGiven(command.ChallengeToken) ? 1 : 0)
        + (IsGiven(command.IdToken) ? 1 : 0);

    private static bool IsGiven(string? value) => !string.IsNullOrWhiteSpace(value);
}
