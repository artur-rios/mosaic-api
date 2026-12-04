namespace ArturRios.Mosaic.Shared.Identity;

/// <summary>
///     Reads the token a Heimdall sign-in returned (Operations &amp; Infrastructure Document §3): it is trusted only
///     when its ES256 signature checks out against the keys Heimdall publishes, it is unexpired, its issuer and
///     audience are the configured ones, it is a full token, and it names an identity of Mosaic's scope.
/// </summary>
public interface IHeimdallTokenReader
{
    /// <summary>The identity <paramref name="token" /> speaks for, or <see langword="null" /> when it cannot be trusted.</summary>
    Task<HeimdallIdentity?> ReadAsync(string token, CancellationToken cancellationToken);
}
