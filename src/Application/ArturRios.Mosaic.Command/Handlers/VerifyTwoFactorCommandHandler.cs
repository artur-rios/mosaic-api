using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Output;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Completes a sign-in's two-factor challenge (UC-02 AF-01, FR-AC-04): relays the challenge and its code, or a
///     recovery code, to Heimdall, and with the token it answers continues at step 3 as a sign-in without a challenge.
/// </summary>
/// <remarks>
///     Heimdall's refusals become AF-05's: a wrong or used code, which the Visitor may try again, and a challenge that
///     expired, was spent by too many guesses or names an identity no longer of the scope, after which the Visitor
///     signs in again. Too many attempts are AF-07's 429; anything else is AF-06's 503.
/// </remarks>
public class VerifyTwoFactorCommandHandler(
    IHeimdallClient heimdall,
    DeviceSignIn deviceSignIn,
    ILogger<VerifyTwoFactorCommandHandler> logger)
    : SignInHandler(deviceSignIn, logger), ICommandHandlerAsync<VerifyTwoFactorCommand, SignInCommandOutput>
{
    // Heimdall's TwoFactorMessages, as its 2fa/verify answers them with a 401.
    public const string FactorInvalid = "The code or recovery code is missing, incorrect, or already used.";
    public const string ChallengeTokenInvalid = "The two-factor challenge is invalid or has expired. Log in again.";
    public const string ScopeNoLongerEligible = "This account is no longer eligible to sign in. Log in again.";

    private static readonly VerifyTwoFactorCommandValidator s_validator = new();

    public async Task<DataOutput<SignInCommandOutput?>> HandleAsync(VerifyTwoFactorCommand command,
        CancellationToken cancellationToken = default)
    {
        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return Failure(validation.Errors.Select(error => error.ErrorMessage).Distinct());
        }

        var request = new HeimdallTwoFactorRequest(command.ChallengeToken!.Trim(), Trimmed(command.Code),
            Trimmed(command.RecoveryCode));

        var result = await heimdall.VerifyTwoFactorAsync(request, cancellationToken);

        if (!result.Answered)
        {
            return Unavailable("Heimdall failed ({Failure})", result.Failure);
        }

        var errors = result.Body?.ErrorList ?? [];

        switch (result.StatusCode)
        {
            case 200 when result.Body?.Data is { RequiresTwoFactor: false } answer:
                return await CompleteAsync(answer, command.Device!, cancellationToken, owner: command.Owner);
            case 401 when errors.Contains(FactorInvalid):
                return Failure(IdentityMessages.CodeWrong);
            case 401 when errors.Contains(ChallengeTokenInvalid) || errors.Contains(ScopeNoLongerEligible):
                return Failure(IdentityMessages.ChallengeExpired);
            case 429:
                return TooManyAttempts<SignInCommandOutput>(result.RetryAfter);
            default:
                return Unavailable("Heimdall answered {StatusCode} outside its contract", result.StatusCode);
        }
    }

    private static string? Trimmed(string? code) => string.IsNullOrWhiteSpace(code) ? null : code.Trim();
}
