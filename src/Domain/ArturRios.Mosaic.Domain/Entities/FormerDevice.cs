using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Moving;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     A device of the vault's previous remote (UC-55 step 2), stored with the vault when a device moves it here, so every
///     device still checks the history entries and comments it signed there (FR-HI-01, FR-SY-21). Made only with the
///     vault's creation, never later, and goes with the account.
/// </summary>
public class FormerDevice : Entity<long>
{
    public long AccountId { get; set; }

    public Account Account { get; set; } = null!;

    /// <summary>Its identifier on the previous remote; unique per account.</summary>
    public Guid PublicId { get; set; }

    public DeviceKind Kind { get; set; }

    /// <summary>Its name there; <see langword="null" /> when the previous remote did not list it any more.</summary>
    public string? Name { get; set; }

    /// <summary>Its Ed25519 public key.</summary>
    public byte[] SigningPublicKey { get; set; } = [];

    /// <summary>The former device <paramref name="key" /> of the account <paramref name="accountId" />.</summary>
    /// <exception cref="ArgumentException"><paramref name="key" /> is not within bounds.</exception>
    public static FormerDevice Of(long accountId, FormerDeviceKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (!key.IsWithinBounds)
        {
            throw new ArgumentException("The former device is not one the server keeps.", nameof(key));
        }

        return new FormerDevice
        {
            AccountId = accountId,
            PublicId = key.PublicId,
            Kind = key.Kind,
            Name = key.Name?.Trim(),
            SigningPublicKey = key.SigningPublicKey
        };
    }
}
