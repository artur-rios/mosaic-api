namespace ArturRios.Mosaic.Shared.Security;

/// <summary>
///     Issues the short-lived access tokens of device sessions (FR-AC-09, NFR-09), signed by the server with
///     <c>MOSAIC_AUTH_SIGNING_KEY</c>. The sign-in use cases issue them; every protected request presents one.
/// </summary>
public interface IAccessTokenIssuer
{
    /// <summary>Issues an access token for <paramref name="identity" />, valid for the configured lifetime.</summary>
    AccessToken Issue(DeviceSessionIdentity identity);
}
