using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Output;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Signs a device in with an email and a password (UC-02 steps 2–3): relays the sign-in to Heimdall in Mosaic's
///     scope (FR-AC-03), and either passes on its two-factor challenge (AF-01) or, with the token Heimdall answered,
///     creates the account the first time (FR-AC-08) and registers the device with a device session (FR-AC-09).
/// </summary>
/// <remarks>
///     <para>
///         Heimdall's refusal of the credentials is AF-02's answer, which says nothing of which was wrong. Heimdall
///         answers a locked identity (AF-03) and one of another scope (AF-04) exactly alike, by design, so they get
///         the same answer: the only "wait and retry" is AF-07's 429, Heimdall's with its <c>Retry-After</c> or
///         Mosaic's own per-address budget. Anything else, Heimdall unreachable included, is AF-06's 503.
///     </para>
///     <para>
///         Only Users of Mosaic's scope sign in here: the sign-in always names Mosaic's scope, and a token of anyone
///         else is answered as wrong credentials. The server's owner signs in here too, by choosing to
///         (<see cref="SignInCommand.Owner" />): then the sign-in names no scope, as Heimdall signs administrators in, and
///         only a Scope Admin of Mosaic's scope is accepted (UC-77).
///     </para>
/// </remarks>
public class SignInCommandHandler(
    IHeimdallClient heimdall,
    DeviceSignIn deviceSignIn,
    ITargetRateLimiter limiter,
    ILogger<SignInCommandHandler> logger)
    : SignInHandler(deviceSignIn, logger), ICommandHandlerAsync<SignInCommand, SignInCommandOutput>
{
    /// <summary>The rate limiter's scope for sign-ins, counted per email address (NFR-08).</summary>
    public const string RateLimitScope = "sign-in";

    /// <summary>The second factors Mosaic knows how to ask for; any other method Heimdall names is left out.</summary>
    public static readonly IReadOnlyList<string> KnownMethods = ["App", "Email"];

    private static readonly SignInCommandValidator s_validator = new();

    public async Task<DataOutput<SignInCommandOutput?>> HandleAsync(SignInCommand command,
        CancellationToken cancellationToken = default)
    {
        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return Failure(validation.Errors.Select(error => error.ErrorMessage).Distinct());
        }

        var email = command.Email!.Trim();

        if (!limiter.TryAcquire(RateLimitScope, email.ToLowerInvariant()))
        {
            return TooManyAttempts<SignInCommandOutput>(limiter.Window);
        }

        // The owner's sign-in is chosen, never a fallback: a User's sign-in Heimdall refused is not retried as an
        // administrator's, which would spend two lockouts and probe the other namespace (FR-PE-09 there).
        var result = command.Owner
            ? await heimdall.SignInAdminAsync(email, command.Password!, cancellationToken)
            : await heimdall.SignInAsync(email, command.Password!, cancellationToken);

        if (!result.Answered)
        {
            return Unavailable("Heimdall failed ({Failure})", result.Failure);
        }

        switch (result.StatusCode)
        {
            case 200 when result.Body?.Data is { RequiresTwoFactor: true } challenge:
                return Challenge(challenge);
            case 200 when result.Body?.Data is { } answer:
                return await CompleteAsync(answer, command.Device!, cancellationToken, owner: command.Owner);
            case 401:
                return Failure(IdentityMessages.CredentialsWrong);
            case 429:
                return TooManyAttempts<SignInCommandOutput>(result.RetryAfter);
            default:
                return Unavailable("Heimdall answered {StatusCode} outside its contract", result.StatusCode);
        }
    }

    private DataOutput<SignInCommandOutput?> Challenge(HeimdallSignIn challenge)
    {
        if (challenge.ChallengeToken is not { Length: > 0 } token)
        {
            return Unavailable("Heimdall asked for a second factor without a challenge");
        }

        return DataOutput<SignInCommandOutput?>.New
            .WithData(new SignInCommandOutput
            {
                RequiresTwoFactor = true,
                ChallengeToken = token,
                TwoFactorMethods = [.. KnownMethods.Where(method => challenge.AvailableMethods?.Contains(method) == true)]
            })
            .WithMessage(IdentityMessages.TwoFactorRequired);
    }
}
