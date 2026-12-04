namespace ArturRios.Mosaic.Shared.Identity;

/// <summary>
///     Reads the token a Heimdall sign-in returned (Operations &amp; Infrastructure Document §3): it is genuine only
///     when its ES256 signature checks out against the keys Heimdall publishes, it is unexpired, its issuer and
///     audience are the configured ones, and it is a full token naming an identity; and it is trusted only when that
///     identity belongs to Mosaic's scope.
/// </summary>
public interface IHeimdallTokenReader
{
    /// <summary>Whom <paramref name="token" /> speaks for, or why it speaks for no one Mosaic serves.</summary>
    Task<HeimdallTokenReading> ReadAsync(string token, CancellationToken cancellationToken);

    /// <summary>
    ///     Whom the subject-rights-only token <paramref name="token" /> speaks for: the token Heimdall answers a sign-in
    ///     of an identity whose processing is restricted with, which admits only that identity's own data-protection
    ///     rights. It is genuine as a full token is (signature, lifetime, issuer), under Heimdall's subject-rights
    ///     audience, the configured audience plus <c>.subject-rights</c>, carrying the mark that goes with it and no
    ///     other token's. It claims no scope, so a User's or a Scope Admin's is trusted on its role alone: only for
    ///     erasing what the identity already holds (UC-08), never to sign in. Any other token, a full one included, is
    ///     <see cref="HeimdallTokenTrust.Untrusted" />.
    /// </summary>
    Task<HeimdallTokenReading> ReadSubjectRightsAsync(string token, CancellationToken cancellationToken);
}

/// <summary>How far a Heimdall token can be trusted.</summary>
public enum HeimdallTokenTrust
{
    /// <summary>
    ///     Not a token Heimdall issued as its contract says: a bad signature or none, expired, another issuer or
    ///     audience, not a full token, or Heimdall's keys out of reach. The server answers as if Heimdall had failed.
    /// </summary>
    Untrusted,

    /// <summary>
    ///     A genuine full token of an identity that is neither a User nor a Scope Admin of Mosaic's scope: someone
    ///     Heimdall knows, and Mosaic does not serve (UC-02 AF-04).
    /// </summary>
    OutsideScope,

    /// <summary>A genuine full token of a User or a Scope Admin of Mosaic's scope.</summary>
    Trusted
}

/// <summary>What <see cref="IHeimdallTokenReader" /> made of a token: its trust, and whom it speaks for when trusted.</summary>
public sealed record HeimdallTokenReading(HeimdallTokenTrust Trust, HeimdallIdentity? Identity)
{
    public static readonly HeimdallTokenReading Untrusted = new(HeimdallTokenTrust.Untrusted, null);

    public static readonly HeimdallTokenReading OutsideScope = new(HeimdallTokenTrust.OutsideScope, null);

    public static HeimdallTokenReading Trusted(HeimdallIdentity identity) =>
        new(HeimdallTokenTrust.Trusted, identity ?? throw new ArgumentNullException(nameof(identity)));
}
