using ArturRios.Mosaic.Shared.Identity;

namespace ArturRios.Mosaic.Infrastructure.Heimdall;

/// <summary>
///     The Google sign-out relay of UC-06 step 2 (FR-AC-13) as it stands today: <b>nothing is relayed</b>. Signing out
///     ends the device session in Mosaic, which is what stops the device's tokens working; Heimdall is not called.
/// </summary>
/// <remarks>
///     <para>
///         Heimdall's Google sign-out needs the person token of the Google User, a bearer token Heimdall issued at
///         sign-in and that lasts an hour; Mosaic does not keep it past the sign-in, and has no credential of its own
///         that Heimdall would accept in its place. Nor would relaying it change anything in Heimdall today: its
///         tokens are stateless, so its sign-out revokes nothing and only confirms that the token may be discarded.
///     </para>
///     <para>
///         When Heimdall offers applications a way to sign an identity out, a relay that calls it replaces this
///         class's registration (<c>IGoogleSignOutRelay</c>).
///     </para>
/// </remarks>
public sealed class UnrelayedGoogleSignOut : IGoogleSignOutRelay
{
    public Task RelayAsync(Guid identityId, CancellationToken cancellationToken) => Task.CompletedTask;
}
