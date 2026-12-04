using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Mosaic.Domain.Accounts;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     A device's session (System Requirements Document §4.6): the hash of its current renewal token and when that
///     stops working. Access tokens are signed and never stored.
/// </summary>
/// <remarks>
///     A renewal token is single-use (NFR-09): renewing (UC-05) replaces it and keeps the hash of the one used, so
///     that a used token presented again is recognised as the reuse it is and ends the session (AF-01), rather than
///     reading as unknown. Only the last one used is kept: an older one is unknown, and is refused as such.
/// </remarks>
public class DeviceSession : Entity<long>
{
    public long DeviceId { get; set; }

    public Device Device { get; set; } = null!;

    /// <summary>The SHA-256 of the current renewal token (<see cref="Sessions.RenewalTokens" />).</summary>
    public byte[] RenewalTokenHash { get; set; } = [];

    /// <summary>The SHA-256 of the renewal token the last renewal used, which no longer works.</summary>
    public byte[]? PreviousRenewalTokenHash { get; set; }

    public DateTimeOffset RenewalExpiresAt { get; set; }

    /// <summary>
    ///     When the session ended: a used renewal token presented again, an expired one, Heimdall no longer reporting
    ///     the identity active, sign-out, removal by another device, closing the account.
    /// </summary>
    public DateTimeOffset? EndedAt { get; set; }

    public bool IsEnded => EndedAt is not null;

    /// <summary>Whether the current renewal token has stopped working at <paramref name="now" />.</summary>
    public bool HasExpiredAt(DateTimeOffset now) => RenewalExpiresAt <= now;

    /// <summary>Whether <paramref name="tokenHash" /> is the hash of the current renewal token.</summary>
    public bool IsCurrent(byte[] tokenHash) => RenewalTokenHash.AsSpan().SequenceEqual(tokenHash);

    /// <summary>Whether <paramref name="tokenHash" /> is the hash of the renewal token the last renewal used.</summary>
    public bool WasRenewedFrom(byte[] tokenHash) =>
        PreviousRenewalTokenHash is not null && PreviousRenewalTokenHash.AsSpan().SequenceEqual(tokenHash);

    /// <summary>
    ///     Replaces the renewal token with <paramref name="renewal" />'s (UC-05 step 3, FR-AC-10), remembering the one
    ///     used, and records the device as active at <paramref name="now" />.
    /// </summary>
    /// <exception cref="InvalidOperationException">The session has ended.</exception>
    public void Renew(RenewalGrant renewal, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(renewal);

        if (IsEnded)
        {
            throw new InvalidOperationException("An ended device session cannot be renewed.");
        }

        PreviousRenewalTokenHash = RenewalTokenHash;
        RenewalTokenHash = renewal.TokenHash;
        RenewalExpiresAt = renewal.ExpiresAt;
        Device.LastActiveAt = now;
    }

    /// <summary>Ends the session at <paramref name="now" />, unless it has already ended.</summary>
    public void End(DateTimeOffset now) => EndedAt ??= now;
}
