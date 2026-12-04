namespace ArturRios.Mosaic.Shared.Security;

/// <summary>A new device session's renewal token: the token handed to the device once, and what the server keeps.</summary>
/// <param name="Token">The token itself. Never stored, never logged.</param>
/// <param name="Hash">Its SHA-256, which the server stores.</param>
/// <param name="ExpiresAt">When it stops working.</param>
public sealed record RenewalToken(string Token, byte[] Hash, DateTimeOffset ExpiresAt);

/// <summary>
///     Issues renewal tokens (FR-AC-09, NFR-09): random, single-use, valid for <c>MOSAIC_AUTH_RENEWAL_TOKEN_DAYS</c>
///     on the server's clock.
/// </summary>
public interface IRenewalTokenIssuer
{
    RenewalToken Issue();
}
