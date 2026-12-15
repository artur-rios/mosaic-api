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
///     Asks Heimdall to email a password-reset link (UC-04 steps 1–3, FR-AC-06) to a User of Mosaic's scope; the
///     link opens the app's reset page, the scope's link base (IR-19).
/// </summary>
/// <remarks>
///     <para>
///         <b>The same answer whoever the address belongs to</b> (FR-AC-06). Nothing here depends on it: the address is
///         checked for its shape alone, counted against its own budget, and relayed; Mosaic looks nothing up by it,
///         and Heimdall answers alike, and in the same time, whether or not it mails a link. So a registered address
///         and an unknown one get the same status, body and timing from Mosaic's code.
///     </para>
///     <para>
///         Too many requests for one address, or from one caller, are AF-04's 429; Heimdall unavailable or answering
///         outside its contract is AF-03's 503. The address is never logged (NFR-10).
///     </para>
///     <para>
///         The server's owner asks by choosing to (<see cref="PasswordRecoveryCommand.Owner" />): the request names no
///         scope, and Heimdall emails an administrator a link to its own reset page, which the answer says (UC-77).
///     </para>
/// </remarks>
public class PasswordRecoveryCommandHandler(
    IHeimdallClient heimdall,
    ITargetRateLimiter limiter,
    ILogger<PasswordRecoveryCommandHandler> logger)
    : ICommandHandlerAsync<PasswordRecoveryCommand, PasswordRecoveryCommandOutput>
{
    /// <summary>The rate limiter's scope for password-reset requests, counted per email address (NFR-08).</summary>
    public const string RateLimitScope = "password-recovery";

    private static readonly PasswordRecoveryCommandValidator s_validator = new();

    public async Task<DataOutput<PasswordRecoveryCommandOutput?>> HandleAsync(PasswordRecoveryCommand command,
        CancellationToken cancellationToken = default)
    {
        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return DataOutput<PasswordRecoveryCommandOutput?>.New
                .WithErrors(validation.Errors.Select(error => error.ErrorMessage).Distinct());
        }

        var email = command.Email!.Trim();

        if (!limiter.TryAcquire(RateLimitScope, email.ToLowerInvariant()))
        {
            return RateLimitedOutput.Refuse<PasswordRecoveryCommandOutput?>(IdentityMessages.TooManyAttempts,
                limiter.Window);
        }

        var result = command.Owner
            ? await heimdall.RequestAdminPasswordResetAsync(email, cancellationToken)
            : await heimdall.RequestPasswordResetAsync(email, cancellationToken);

        switch (result)
        {
            case { Answered: true, StatusCode: 200 }:
                return DataOutput<PasswordRecoveryCommandOutput?>.New
                    .WithData(new PasswordRecoveryCommandOutput())
                    .WithMessage(command.Owner
                        ? IdentityMessages.OwnerPasswordResetRequested
                        : IdentityMessages.PasswordResetRequested);
            case { Answered: true, StatusCode: 429 }:
                return RateLimitedOutput.Refuse<PasswordRecoveryCommandOutput?>(IdentityMessages.TooManyAttempts,
                    result.RetryAfter);
            default:
                logger.LogWarning("A password reset could not be requested: Heimdall answered {Failure} {StatusCode}",
                    result.Failure, result.StatusCode);

                return DataOutput<PasswordRecoveryCommandOutput?>.New
                    .WithError(IdentityMessages.PasswordResetUnavailable);
        }
    }
}
