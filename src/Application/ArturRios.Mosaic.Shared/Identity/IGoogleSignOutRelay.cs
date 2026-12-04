namespace ArturRios.Mosaic.Shared.Identity;

/// <summary>
///     Relays a device's sign-out to Heimdall for a Google identity (UC-06 step 2, FR-AC-13), once the device session
///     has ended in Mosaic. An identity that signs in with a password has nothing to relay.
/// </summary>
/// <remarks>
///     <para>
///         Heimdall's Google sign-out (<c>POST /api/auth/google/sign-out</c>, its UC-26) takes nothing but a bearer
///         token: the person token Heimdall issued at that Google sign-in, which names the Google User. Mosaic keeps no
///         such token: it reads the one Heimdall answers a sign-in with, opens the device session, and lets it go,
///         since it lasts an hour and cannot be renewed (see <see cref="IIdentityStatusChecker" />). Mosaic does not
///         record whether an identity is a Google one either. And under Heimdall's stateless tokens the endpoint
///         revokes nothing: it checks that the caller is a live Google User and answers that the token may be
///         discarded, so Heimdall keeps no Google session that a relay would end.
///     </para>
///     <para>
///         Until Heimdall offers applications a way to sign an identity out, the server registers
///         <c>UnrelayedGoogleSignOut</c>, which sends nothing. The sign-out handler already calls the relay after
///         ending the session, so a real relay replaces only that registration.
///     </para>
/// </remarks>
public interface IGoogleSignOutRelay
{
    /// <summary>
    ///     Relays the sign-out of the Heimdall identity <paramref name="identityId" /> when it is a Google identity.
    ///     Never fails the sign-out: Heimdall's failures are its own to log.
    /// </summary>
    Task RelayAsync(Guid identityId, CancellationToken cancellationToken);
}
