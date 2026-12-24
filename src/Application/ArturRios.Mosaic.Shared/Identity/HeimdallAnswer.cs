namespace ArturRios.Mosaic.Shared.Identity;

/// <summary>
///     Heimdall's response envelope (its <c>DataOutput</c>): the data, and its canonical errors and messages. The
///     errors are read to decide what to answer, and are never passed on to the app (FR-AC-17).
/// </summary>
/// <typeparam name="T">The data's type.</typeparam>
public sealed record HeimdallAnswer<T>(T? Data, IReadOnlyList<string>? Errors = null, IReadOnlyList<string>? Messages = null)
{
    /// <summary>Heimdall's errors; empty when it sent none.</summary>
    public IReadOnlyList<string> ErrorList => Errors ?? [];
}

/// <summary>Heimdall's answer to an invitation code check: only whether the code would be accepted now.</summary>
public sealed record HeimdallInvitationCheck(bool Valid);

/// <summary>Heimdall's answer to a registration with an invitation code: the public identifier of the new identity.</summary>
public sealed record HeimdallRegistration(Guid? PersonId);

/// <summary>
///     Heimdall's answer to a sign-in, or to a two-factor challenge completed: its token, or a two-factor challenge
///     (UC-02 AF-01) with the methods the identity can answer it by, and whether processing of the identity is
///     restricted, which makes the token a subject-rights-only one: never accepted to sign in, only to close the account
///     (UC-08).
/// </summary>
/// <param name="Token">The full token; <see langword="null" /> when a challenge was issued instead.</param>
/// <param name="RequiresTwoFactor">Whether the answer is a challenge.</param>
/// <param name="ProcessingRestricted">Whether the token is a subject-rights-only one.</param>
/// <param name="ChallengeToken">The challenge, redeemed at <c>api/auth/2fa/verify</c>. Never logged.</param>
/// <param name="AvailableMethods">The second factors the identity has: <c>App</c>, <c>Email</c> or both.</param>
public sealed record HeimdallSignIn(
    string? Token,
    bool RequiresTwoFactor,
    bool ProcessingRestricted,
    string? ChallengeToken = null,
    IReadOnlyList<string>? AvailableMethods = null);

/// <summary>
///     A two-factor challenge's answer relayed to Heimdall (FR-AC-04): the challenge, and either the code from the
///     authenticator app or the email, or a recovery code. Never logged.
/// </summary>
public sealed record HeimdallTwoFactorRequest(string ChallengeToken, string? Code, string? RecoveryCode);

/// <summary>
///     A Google sign-in relayed to Heimdall in Mosaic's scope (FR-AC-05): the Google ID token, the nonce the app asked
///     Google for it with, and the invitation code for an identity's first sign-in. Never logged.
/// </summary>
public sealed record HeimdallGoogleSignInRequest(string IdToken, string? Nonce, string? InvitationCode);

/// <summary>A registration relayed to Heimdall in Mosaic's scope (FR-AC-01). Never logged.</summary>
public sealed record HeimdallRegistrationRequest(string Name, string Email, string Password, string InvitationCode);

/// <summary>
///     The name and email Heimdall holds for an identity, from its own record read with its own token (UC-07), and
///     whether Heimdall verified that email: an answer without it counts as unverified. Personal data: never logged.
/// </summary>
public sealed record HeimdallProfile(string? Name, string? Email, bool EmailVerified = false);

/// <summary>Which of Heimdall's two kinds of identity signed in, which decides where its own record is read.</summary>
public enum HeimdallIdentityKind
{
    /// <summary>A person with a password: registered with an invitation, signed in with a password.</summary>
    Person,

    /// <summary>A Google User of Mosaic's scope, signed in through Google.</summary>
    GoogleUser
}
