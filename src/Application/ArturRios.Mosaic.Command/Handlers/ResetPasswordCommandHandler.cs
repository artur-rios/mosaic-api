using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Output;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Sets a new password with the token of a reset link (UC-04 step 4, FR-AC-06): relays both to Heimdall, which
///     sets the password. Only the identity's password changes: the vault, its envelopes and its passphrase are not the
///     server's to touch, and the answer says so (step 5).
/// </summary>
/// <remarks>
///     <para>
///         Heimdall's answers are translated, never passed on (FR-AC-17): its three refusals of a token, unknown,
///         expired and already used, are one in Mosaic's words, the link no longer works (AF-01); its refusals of the
///         new password are AF-02's field errors; too many attempts a 429 with its wait (AF-04); and anything else,
///         Heimdall unreachable included, AF-03's 503.
///     </para>
///     <para>
///         Neither the token nor the password is logged (NFR-10): the log says what failed, with Heimdall's status.
///     </para>
/// </remarks>
public class ResetPasswordCommandHandler(IHeimdallClient heimdall, ILogger<ResetPasswordCommandHandler> logger)
    : ICommandHandlerAsync<ResetPasswordCommand, ResetPasswordCommandOutput>
{
    private static readonly ResetPasswordCommandValidator s_validator = new();

    /// <summary>Heimdall's refusals of a reset token (its AuthMessages): each means the link no longer works.</summary>
    private static readonly HashSet<string> s_tokenErrors = new(StringComparer.Ordinal)
    {
        "Invalid token.", "Token expired.", "Token already used.", "Token is required."
    };

    /// <summary>Heimdall's refusals of the new password, and Mosaic's words for them.</summary>
    private static readonly Dictionary<string, string> s_passwordErrors = new(StringComparer.Ordinal)
    {
        ["Password is required."] = IdentityMessages.PasswordRequired,
        ["Password must be at least 8 characters."] = IdentityMessages.PasswordTooShort
    };

    public async Task<DataOutput<ResetPasswordCommandOutput?>> HandleAsync(ResetPasswordCommand command,
        CancellationToken cancellationToken = default)
    {
        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return Failure(validation.Errors.Select(error => error.ErrorMessage).Distinct());
        }

        var result = await heimdall.ResetPasswordAsync(command.Token!.Trim(), command.NewPassword!, cancellationToken);

        if (!result.Answered)
        {
            return Unavailable(result);
        }

        var errors = result.Body?.ErrorList ?? [];

        switch (result.StatusCode)
        {
            case 200:
                return DataOutput<ResetPasswordCommandOutput?>.New
                    .WithData(new ResetPasswordCommandOutput())
                    .WithMessage(IdentityMessages.PasswordChanged);
            case 400 when errors.Any(s_tokenErrors.Contains):
                return Failure([IdentityMessages.ResetLinkUnusable]);
            case 400 when errors.Count > 0 && errors.All(s_passwordErrors.ContainsKey):
                return Failure(errors.Select(error => s_passwordErrors[error]).Distinct());
            case 429:
                return RateLimitedOutput.Refuse<ResetPasswordCommandOutput?>(IdentityMessages.TooManyAttempts,
                    result.RetryAfter);
            default:
                return Unavailable(result);
        }
    }

    private DataOutput<ResetPasswordCommandOutput?> Unavailable(HeimdallResult<HeimdallAnswer<object>> result)
    {
        logger.LogWarning("A password could not be reset: Heimdall answered {Failure} {StatusCode}", result.Failure,
            result.StatusCode);

        return Failure([IdentityMessages.PasswordResetUnavailable]);
    }

    private static DataOutput<ResetPasswordCommandOutput?> Failure(IEnumerable<string> errors) =>
        DataOutput<ResetPasswordCommandOutput?>.New.WithErrors(errors);
}
