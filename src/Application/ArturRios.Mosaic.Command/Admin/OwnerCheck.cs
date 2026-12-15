using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Identity;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Admin;

/// <summary>How the Owner's re-authentication ended.</summary>
public enum OwnerCheckOutcome
{
    /// <summary>The caller is the Owner: a Scope Admin of Mosaic's scope, whose identity the account belongs to.</summary>
    Owner,

    /// <summary>Heimdall asked for a second factor: the challenge goes back to the caller with its methods.</summary>
    Challenge,

    /// <summary>Refused: <see cref="OwnerCheckResult.Refusal" /> says why.</summary>
    Refused,

    /// <summary>Heimdall asked the caller to wait: <see cref="OwnerCheckResult.RetryAfter" />.</summary>
    TooManyAttempts
}

/// <summary>What <see cref="OwnerCheck" /> made of a re-authentication.</summary>
public sealed record OwnerCheckResult(
    OwnerCheckOutcome Outcome,
    GrantRefusal? Refusal = null,
    string? ChallengeToken = null,
    IReadOnlyList<string>? Methods = null,
    TimeSpan? RetryAfter = null);

/// <summary>A re-authentication's credentials: a password, or the answer to the challenge it was answered with.</summary>
public sealed record OwnerCredentials(string? Password, string? ChallengeToken, string? Code, string? RecoveryCode);

/// <summary>
///     Whether the calling account is the Owner's (UC-77 step 2, FR-BL-11, BR-66), proved afresh on every request: a
///     device session carries no admin authority, since the server cannot re-check a Heimdall role when it is renewed
///     (UC-05). The request carries the password, which is signed in with at Heimdall without a scope, under the email the
///     account keeps (UC-07); or the answer to the challenge that answered it, as UC-08's closure does, nothing being kept
///     between the two.
/// </summary>
/// <remarks>
///     <para>
///         The token Heimdall answers with must be trusted as a Scope Admin's that owns Mosaic's scope, and name the very
///         identity the account belongs to; anything else, a Scope Admin of another scope, a System Admin, or another
///         identity than the account's, is <c>not-owner</c>. The token is then dropped: never answered, kept or logged.
///     </para>
///     <para>
///         Heimdall's refusals are answered as 403s with their codes, never 401s, since the device's own session is fine.
///         Heimdall unavailable, or a token that cannot be trusted, is <c>grant-unavailable</c> (FR-AC-17). Nothing about
///         the identity is logged (NFR-10): a refusal is logged by its kind alone.
///     </para>
/// </remarks>
public class OwnerCheck(IHeimdallClient heimdall, IHeimdallTokenReader heimdallTokens, ILogger<OwnerCheck> logger)
{
    /// <summary>The second factors Mosaic knows how to ask for.</summary>
    private static readonly IReadOnlyList<string> s_knownMethods = ["App", "Email"];

    /// <summary>Re-authenticates <paramref name="account" />'s identity with <paramref name="credentials" />.</summary>
    public async Task<OwnerCheckResult> CheckAsync(Account account, OwnerCredentials credentials,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(credentials);

        if (!string.IsNullOrEmpty(credentials.Password))
        {
            // The account keeps the email Heimdall held at its last sign-in: without one it cannot be the Owner's yet.
            if (account.Email is not { Length: > 0 } email)
            {
                logger.LogWarning("Refused an owner's re-authentication: the account keeps no email");

                return Refused(GrantRefusal.NotOwner);
            }

            var signIn = await heimdall.SignInAdminAsync(email.ToLowerInvariant(), credentials.Password,
                cancellationToken);

            if (!signIn.Answered)
            {
                return Unavailable("Heimdall failed ({Failure})", signIn.Failure);
            }

            return signIn.StatusCode switch
            {
                200 when signIn.Body?.Data is { RequiresTwoFactor: true } challenge => Challenge(challenge),
                200 when signIn.Body?.Data is { } answer => await IdentityOfAsync(answer, account, cancellationToken),
                401 => Refused(GrantRefusal.PasswordWrong),
                429 => new OwnerCheckResult(OwnerCheckOutcome.TooManyAttempts, RetryAfter: signIn.RetryAfter),
                _ => Unavailable("Heimdall answered {StatusCode} outside its contract", signIn.StatusCode)
            };
        }

        var request = new HeimdallTwoFactorRequest(credentials.ChallengeToken!.Trim(), Trimmed(credentials.Code),
            Trimmed(credentials.RecoveryCode));
        var verified = await heimdall.VerifyTwoFactorAsync(request, cancellationToken);

        if (!verified.Answered)
        {
            return Unavailable("Heimdall failed ({Failure})", verified.Failure);
        }

        var errors = verified.Body?.ErrorList ?? [];

        return verified.StatusCode switch
        {
            200 when verified.Body?.Data is { RequiresTwoFactor: false } answer =>
                await IdentityOfAsync(answer, account, cancellationToken),
            401 when errors.Contains(Handlers.VerifyTwoFactorCommandHandler.FactorInvalid) =>
                Refused(GrantRefusal.CodeWrong),
            401 when errors.Contains(Handlers.VerifyTwoFactorCommandHandler.ChallengeTokenInvalid)
                     || errors.Contains(Handlers.VerifyTwoFactorCommandHandler.ScopeNoLongerEligible) =>
                Refused(GrantRefusal.ChallengeExpired),
            429 => new OwnerCheckResult(OwnerCheckOutcome.TooManyAttempts, RetryAfter: verified.RetryAfter),
            _ => Unavailable("Heimdall answered {StatusCode} outside its contract", verified.StatusCode)
        };
    }

    private async Task<OwnerCheckResult> IdentityOfAsync(HeimdallSignIn answer, Account account,
        CancellationToken cancellationToken)
    {
        // A restricted identity is answered with a subject-rights-only token, which grants nothing here.
        if (answer.ProcessingRestricted)
        {
            logger.LogWarning("Refused an owner's re-authentication: the identity's processing is restricted");

            return Refused(GrantRefusal.NotOwner);
        }

        if (answer.Token is not { Length: > 0 } token)
        {
            return Unavailable("Heimdall answered without a token");
        }

        var reading = await heimdallTokens.ReadAsync(token, cancellationToken);

        switch (reading.Trust)
        {
            case HeimdallTokenTrust.Untrusted:
                return Unavailable("Heimdall's token could not be trusted");
            case HeimdallTokenTrust.Trusted when reading.Identity!.Role != HeimdallRole.ScopeAdmin:
                logger.LogWarning(
                    "Refused an owner's re-authentication: Heimdall answered a token that is not a Scope Admin's");

                return Refused(GrantRefusal.NotOwner);
            case HeimdallTokenTrust.Trusted when reading.Identity.IdentityId != account.HeimdallIdentityId:
                logger.LogWarning(
                    "Refused an owner's re-authentication: the Scope Admin is not the identity the account belongs to");

                return Refused(GrantRefusal.NotOwner);
            case HeimdallTokenTrust.Trusted:
                return new OwnerCheckResult(OwnerCheckOutcome.Owner);
            default:
                logger.LogWarning(
                    "Refused an owner's re-authentication: Heimdall answered a token that is not a Scope Admin of Mosaic's scope");

                return Refused(GrantRefusal.NotOwner);
        }
    }

    private OwnerCheckResult Challenge(HeimdallSignIn challenge)
    {
        if (challenge.ChallengeToken is not { Length: > 0 } token)
        {
            return Unavailable("Heimdall asked for a second factor without a challenge");
        }

        return new OwnerCheckResult(OwnerCheckOutcome.Challenge, ChallengeToken: token,
            Methods: [.. s_knownMethods.Where(method => challenge.AvailableMethods?.Contains(method) == true)]);
    }

    private static OwnerCheckResult Refused(GrantRefusal refusal) => new(OwnerCheckOutcome.Refused, refusal);

    private OwnerCheckResult Unavailable(string reason, params object?[] values)
    {
#pragma warning disable CA2254 // The reasons are fixed text, chosen in this class.
        logger.LogWarning("An owner's re-authentication could not be completed: " + reason, values);
#pragma warning restore CA2254

        return Refused(GrantRefusal.Unavailable);
    }

    private static string? Trimmed(string? code) => string.IsNullOrWhiteSpace(code) ? null : code.Trim();

    /// <summary>Whether <paramref name="credentials" /> hold exactly one way of re-authenticating, well formed.</summary>
    public static string? Problem(OwnerCredentials credentials)
    {
        ArgumentNullException.ThrowIfNull(credentials);

        var password = !string.IsNullOrEmpty(credentials.Password);
        var challenge = !string.IsNullOrWhiteSpace(credentials.ChallengeToken);

        if (password == challenge)
        {
            return Shared.Messages.AdminMessages.OwnerReauthenticationRequired;
        }

        if (password)
        {
            return null;
        }

        if (!VerifyTwoFactorCommandValidator.IsChallenge(credentials.ChallengeToken))
        {
            return Shared.Messages.AdminMessages.OwnerChallengeExpired;
        }

        var code = !string.IsNullOrWhiteSpace(credentials.Code);

        if (code == !string.IsNullOrWhiteSpace(credentials.RecoveryCode))
        {
            return Shared.Messages.AdminMessages.OwnerCodeRequired;
        }

        return (code ? credentials.Code : credentials.RecoveryCode)!.Trim().Length
               > VerifyTwoFactorCommandValidator.MaximumCodeLength
            ? Shared.Messages.AdminMessages.OwnerCodeWrong
            : null;
    }
}
