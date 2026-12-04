namespace ArturRios.Mosaic.Shared.Identity;

/// <summary>What Heimdall says of an identity at a renewal (UC-05 step 2, FR-AC-11).</summary>
public enum IdentityStatus
{
    /// <summary>Still a User or a Scope Admin of Mosaic's scope: the session is renewed.</summary>
    Active,

    /// <summary>
    ///     Not asked: no check is made yet (<see cref="IIdentityStatusChecker" />), so the session is renewed as for
    ///     <see cref="Active" />.
    /// </summary>
    NotChecked,

    /// <summary>
    ///     Deleted, outside Mosaic's scope, with another role, or with its processing restricted: the session ends
    ///     (AF-02).
    /// </summary>
    Gone,

    /// <summary>Heimdall unreachable or answering unexpectedly: the session is kept and the renewal fails (AF-03).</summary>
    Unavailable
}

/// <summary>
///     Asks Heimdall whether an identity is still an active User or Scope Admin of Mosaic's scope, on every renewal of a
///     device session (UC-05 step 2, FR-AC-11).
/// </summary>
/// <remarks>
///     Heimdall offers no way to ask this yet: its person tokens last an hour and cannot be refreshed, its application
///     tokens cannot read identities, and the trusted caller key grants nothing but per-user rate limits. Until it
///     offers an identity-status endpoint for applications, the server registers
///     <c>UncheckedIdentityStatusChecker</c>, which answers <see cref="IdentityStatus.NotChecked" />: renewal does not
///     re-check the identity. The renewal itself already handles every answer, so the real check replaces only the
///     registration.
/// </remarks>
public interface IIdentityStatusChecker
{
    /// <summary>The status of the Heimdall identity <paramref name="identityId" />. Never throws for Heimdall's failures.</summary>
    Task<IdentityStatus> CheckAsync(Guid identityId, CancellationToken cancellationToken);
}
