using ArturRios.Mosaic.Shared.Health;

namespace ArturRios.Mosaic.Shared.Identity;

/// <summary>
///     The one way the server reaches Heimdall (Operations &amp; Infrastructure Document, IR-04). It follows no
///     redirect, bounds each answer's size and time, never logs a body, and fails closed with a
///     <see cref="HeimdallFailure" />. The identity use cases (UC-01 onwards) add their calls to it.
/// </summary>
public interface IHeimdallClient
{
    /// <summary>
    ///     How Heimdall is doing, from its readiness probe: <see cref="HealthStatuses.Healthy" /> when it is
    ///     ready, <see cref="HealthStatuses.Degraded" /> when it answers but is not ready, and
    ///     <see cref="HealthStatuses.Unhealthy" /> when it cannot be reached.
    /// </summary>
    Task<string> CheckReadinessAsync(CancellationToken cancellationToken);

    /// <summary>Whether an invitation code would be accepted in Mosaic's scope now (FR-AC-02): <c>POST api/auth/invitations/check</c>.</summary>
    Task<HeimdallResult<HeimdallAnswer<HeimdallInvitationCheck>>> CheckInvitationAsync(string code,
        CancellationToken cancellationToken);

    /// <summary>Registers a User in Mosaic's scope with an invitation code (FR-AC-01): <c>POST api/auth/register</c>.</summary>
    Task<HeimdallResult<HeimdallAnswer<HeimdallRegistration>>> RegisterAsync(HeimdallRegistrationRequest request,
        CancellationToken cancellationToken);

    /// <summary>Signs an identity of Mosaic's scope in with its email and password (FR-AC-03): <c>POST api/auth/login</c>.</summary>
    Task<HeimdallResult<HeimdallAnswer<HeimdallSignIn>>> SignInAsync(string email, string password,
        CancellationToken cancellationToken);

    /// <summary>
    ///     Signs a Scope Admin or System Admin in with its email and password, without a scope (Heimdall FR-AU-02):
    ///     <c>POST api/auth/login</c> with no <c>scopeId</c>, so Heimdall looks the address up among its administrators
    ///     only. The Owner's sign-in and re-authentication (UC-77) use it; what the token speaks for is the caller's to
    ///     check.
    /// </summary>
    Task<HeimdallResult<HeimdallAnswer<HeimdallSignIn>>> SignInAdminAsync(string email, string password,
        CancellationToken cancellationToken);

    /// <summary>
    ///     Completes a sign-in's two-factor challenge with a code or a recovery code (FR-AC-04):
    ///     <c>POST api/auth/2fa/verify</c>. Heimdall answers with the full token, as a sign-in without a challenge does.
    /// </summary>
    Task<HeimdallResult<HeimdallAnswer<HeimdallSignIn>>> VerifyTwoFactorAsync(HeimdallTwoFactorRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    ///     Signs a Google account in to Mosaic's scope, creating its identity on first use with an invitation code
    ///     (FR-AC-05): <c>POST api/auth/google</c>. Heimdall answers with a full token, as a sign-in does; a Google
    ///     identity is never challenged for a second factor.
    /// </summary>
    Task<HeimdallResult<HeimdallAnswer<HeimdallSignIn>>> GoogleSignInAsync(HeimdallGoogleSignInRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    ///     Asks Heimdall to email a new code for a sign-in's challenge (FR-AC-04):
    ///     <c>POST api/auth/2fa/challenge/resend</c>. Heimdall answers alike whether or not a code went out.
    /// </summary>
    Task<HeimdallResult<HeimdallAnswer<object>>> ResendTwoFactorCodeAsync(string challengeToken,
        CancellationToken cancellationToken);

    /// <summary>
    ///     Asks Heimdall to email a password-reset link to a User of Mosaic's scope (FR-AC-06):
    ///     <c>POST api/auth/password-recovery</c>. Heimdall answers alike, and in the same time, whether or not the
    ///     address belongs to anyone; the link's base is the scope's (IR-19).
    /// </summary>
    Task<HeimdallResult<HeimdallAnswer<object>>> RequestPasswordResetAsync(string email,
        CancellationToken cancellationToken);

    /// <summary>
    ///     Asks Heimdall to email a password-reset link to the Owner, the Scope Admin who owns Mosaic's scope (UC-04,
    ///     UC-77): <c>POST api/auth/password-recovery</c> with Mosaic's <c>scopeId</c> and <c>scopeAdmin: true</c>
    ///     (Heimdall FR-PR-09), so Heimdall seeks only that scope's owner, never a User of the same address. Heimdall
    ///     answers alike whether or not the address belongs to anyone; the email comes from the scope's sender and,
    ///     while the Owner is the scope's only owner, its link opens the scope's reset page, as a User's does (IR-19).
    /// </summary>
    Task<HeimdallResult<HeimdallAnswer<object>>> RequestOwnerPasswordResetAsync(string email,
        CancellationToken cancellationToken);

    /// <summary>
    ///     Sets a new password with the token the reset link carries (FR-AC-06): <c>POST api/auth/password-reset</c>.
    ///     The token names the identity on its own, so nothing else is sent.
    /// </summary>
    Task<HeimdallResult<HeimdallAnswer<object>>> ResetPasswordAsync(string token, string newPassword,
        CancellationToken cancellationToken);

    /// <summary>
    ///     Reads the identity's own record with the token a sign-in just returned, for its name and email (UC-07,
    ///     FR-AC-14): <c>GET api/persons/{id}</c> for a person, <c>GET api/scopes/{scopeId}/google-users/{id}</c> for a
    ///     Google User. Heimdall lets anyone read their own record; Mosaic keeps no token to read it later.
    /// </summary>
    /// <param name="token">The identity's full token, sent as its bearer token. Never logged.</param>
    /// <param name="kind">Which kind of identity it is, which decides the record read.</param>
    /// <param name="identityId">The identity's public identifier, from its token.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<HeimdallResult<HeimdallAnswer<HeimdallProfile>>> ReadOwnProfileAsync(string token, HeimdallIdentityKind kind,
        Guid identityId, CancellationToken cancellationToken);
}
