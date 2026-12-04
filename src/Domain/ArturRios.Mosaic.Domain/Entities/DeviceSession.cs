using ArturRios.Data.Relational.Core.Entities;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     A device's session (System Requirements Document §4.6): the hash of its current renewal token and when that
///     stops working. Access tokens are signed and never stored.
/// </summary>
public class DeviceSession : Entity<long>
{
    public long DeviceId { get; set; }

    public Device Device { get; set; } = null!;

    /// <summary>The SHA-256 of the current renewal token (<see cref="Sessions.RenewalTokens" />).</summary>
    public byte[] RenewalTokenHash { get; set; } = [];

    public DateTimeOffset RenewalExpiresAt { get; set; }

    /// <summary>When the session ended: sign-out, removal by another device, closing the account.</summary>
    public DateTimeOffset? EndedAt { get; set; }
}
