using System.Buffers.Text;
using System.Text.Json;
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
///     Signs a device in through Google (UC-03 steps 2–4): relays the app's Google ID token, its nonce and, on an
///     identity's first sign-in, its invitation code to Heimdall in Mosaic's scope (FR-AC-05); with the token Heimdall
///     answers, creates the account the first time (FR-AC-08) and registers the device with a device session
///     (FR-AC-09).
/// </summary>
/// <remarks>
///     <para>
///         Heimdall's refusals are translated, never passed on (FR-AC-17): a token it does not accept is AF-02's "try
///         again"; a new Google account without a valid invitation is AF-01's invite-only answer; an address that
///         already belongs to a password identity, or one Google has not verified, are told apart so the Visitor
///         knows what to do; too many attempts are a 429 with Heimdall's wait. Google sign-in turned off for the
///         scope, and anything else, Heimdall unreachable included, is AF-04's 503.
///     </para>
///     <para>
///         Attempts are counted per Google account (NFR-08), by the token's subject read without trusting it, since
///         only Heimdall verifies the token; a token whose subject cannot be read is not Google's, and Heimdall is not
///         asked.
///     </para>
/// </remarks>
public class GoogleSignInCommandHandler(
    IHeimdallClient heimdall,
    DeviceSignIn deviceSignIn,
    ITargetRateLimiter limiter,
    ILogger<GoogleSignInCommandHandler> logger)
    : SignInHandler(deviceSignIn, logger), ICommandHandlerAsync<GoogleSignInCommand, SignInCommandOutput>
{
    /// <summary>The rate limiter's scope for Google sign-ins, counted per Google account (NFR-08).</summary>
    public const string RateLimitScope = "google-sign-in";

    // Heimdall's AuthMessages, as UC-25 there answers them.
    public const string RegistrationByInvitationOnly = "This scope accepts registrations by invitation only.";
    public const string InvitationCodeInvalid = "This invitation code is not valid.";
    public const string GoogleEmailNotVerified = "Google sign-up requires a verified email address.";

    private static readonly GoogleSignInCommandValidator s_validator = new();

    public async Task<DataOutput<SignInCommandOutput?>> HandleAsync(GoogleSignInCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.Owner)
        {
            return Failure(IdentityMessages.OwnerSignsInWithPassword);
        }

        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return Failure(validation.Errors.Select(error => error.ErrorMessage).Distinct());
        }

        var idToken = command.IdToken!.Trim();

        if (SubjectOf(idToken) is not { } subject)
        {
            return Failure(IdentityMessages.GoogleSignInFailed);
        }

        if (!limiter.TryAcquire(RateLimitScope, subject))
        {
            return TooManyAttempts<SignInCommandOutput>(limiter.Window);
        }

        var request = new HeimdallGoogleSignInRequest(idToken, Trimmed(command.Nonce), Trimmed(command.InvitationCode));
        var result = await heimdall.GoogleSignInAsync(request, cancellationToken);

        if (!result.Answered)
        {
            return Unavailable("Heimdall failed ({Failure})", result.Failure);
        }

        var errors = result.Body?.ErrorList ?? [];

        switch (result.StatusCode)
        {
            case 200 when result.Body?.Data is { RequiresTwoFactor: false } answer:
                return await CompleteAsync(answer, command.Device!, cancellationToken,
                    outsideScope: IdentityMessages.GoogleSignInFailed, kind: HeimdallIdentityKind.GoogleUser);
            case 401:
                return Failure(IdentityMessages.GoogleSignInFailed);
            case 403 when errors.Contains(RegistrationByInvitationOnly):
            case 400 when errors.Contains(InvitationCodeInvalid):
                return Failure(IdentityMessages.InviteOnly);
            case 403 when errors.Contains(GoogleEmailNotVerified):
                return Failure(IdentityMessages.GoogleEmailUnverified);
            case 409:
                return Failure(IdentityMessages.GoogleEmailHasPassword);
            case 429:
                return TooManyAttempts<SignInCommandOutput>(result.RetryAfter);
            default:
                // Google sign-in turned off for the scope (403) lands here too: the Visitor can only try later.
                return Unavailable("Heimdall answered {StatusCode} outside its contract", result.StatusCode);
        }
    }

    /// <summary>
    ///     The <c>sub</c> claim of a JWT's claims segment, read without verifying anything: only to count attempts.
    ///     <see langword="null" /> when the token is not a JWT with a subject.
    /// </summary>
    public static string? SubjectOf(string idToken)
    {
        var segments = idToken.Split('.');

        if (segments.Length != 3 || !Base64Url.IsValid(segments[1]))
        {
            return null;
        }

        try
        {
            using var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(segments[1]));

            return claims.RootElement.ValueKind == JsonValueKind.Object
                   && claims.RootElement.TryGetProperty("sub", out var sub)
                   && sub.ValueKind == JsonValueKind.String
                   && sub.GetString() is { Length: > 0 } value
                ? value
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
