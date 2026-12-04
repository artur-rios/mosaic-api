using ArturRios.Mosaic.Shared.Identity;

namespace ArturRios.Mosaic.Infrastructure.Heimdall;

/// <summary>
///     The identity check of a renewal (UC-05 step 2, FR-AC-11) as it stands today: <b>not made</b>. It answers
///     <see cref="IdentityStatus.NotChecked" /> for every identity, without calling Heimdall, and the renewal goes on as
///     for an active one.
/// </summary>
/// <remarks>
///     <para>
///         Heimdall offers no way for the server to ask whether an identity is still an active User or Scope Admin of
///         Mosaic's scope: its person tokens last an hour and cannot be refreshed, while a device session lasts as long
///         as its renewal tokens (<c>MOSAIC_AUTH_RENEWAL_TOKEN_DAYS</c>); its application tokens cannot read identities;
///         and the trusted caller key grants nothing but per-user rate limits. Until Heimdall offers an identity-status
///         endpoint for applications, renewal does not re-check the identity, so a device stays signed in after its
///         identity is deleted, leaves the scope, changes role or has its processing restricted, until its renewal
///         token expires or the session is ended in Mosaic.
///     </para>
///     <para>
///         The renewal already ends the session for <see cref="IdentityStatus.Gone" /> (AF-02) and keeps it for
///         <see cref="IdentityStatus.Unavailable" /> (AF-03), so the real check replaces only this class's registration.
///     </para>
/// </remarks>
public sealed class UncheckedIdentityStatusChecker : IIdentityStatusChecker
{
    public Task<IdentityStatus> CheckAsync(Guid identityId, CancellationToken cancellationToken) =>
        Task.FromResult(IdentityStatus.NotChecked);
}
