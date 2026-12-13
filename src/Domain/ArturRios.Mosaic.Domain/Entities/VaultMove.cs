using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Moving;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     The record that a device moved the account's vault to another remote (UC-55 step 4, FR-RM-05): where to, by which
///     device and when. One per account. Once it exists, the server answers the change feed and every write with it, so
///     the other devices stop syncing here and connect to the new remote (step 5), while it keeps serving what it holds
///     for download (AF-04). Nothing of the vault is deleted by it.
/// </summary>
public class VaultMove : Entity<long>
{
    public long AccountId { get; set; }

    public Account Account { get; set; } = null!;

    public VaultMoveKind Kind { get; set; }

    /// <summary>The new remote's address: a server's URL; none for a device.</summary>
    public string? Address { get; set; }

    /// <summary>The device that moved it.</summary>
    public long DeviceId { get; set; }

    public Device Device { get; set; } = null!;

    public DateTimeOffset MovedAt { get; set; }

    /// <summary>Where it went, as recorded.</summary>
    public VaultMoveTarget Target => new(Kind, Address);

    /// <summary>
    ///     The move of the account <paramref name="accountId" />'s vault to <paramref name="target" /> by its device
    ///     <paramref name="deviceId" />.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="target" /> is not valid.</exception>
    public static VaultMove Of(long accountId, long deviceId, VaultMoveTarget target, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (!target.IsValid)
        {
            throw new ArgumentException("The move's target is not one the server records.", nameof(target));
        }

        return new VaultMove
        {
            AccountId = accountId,
            Kind = target.Kind,
            Address = target.Address,
            DeviceId = deviceId,
            MovedAt = now
        };
    }
}
