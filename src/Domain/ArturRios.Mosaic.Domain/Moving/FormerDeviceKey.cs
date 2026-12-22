using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Moving;

/// <summary>
///     A device of the vault's previous remote, as the device moving the vault carries it into this one (UC-55 step 2):
///     its identifier there, its kind, its name when the previous remote listed it, and its Ed25519 public key, which
///     checks the history entries and comments it signed before the move. It is no device of this server: it has no
///     session, and the devices accept no item revision it signed.
/// </summary>
/// <param name="PublicId">Its identifier on the previous remote, named in what it signed.</param>
/// <param name="Kind">A full device or an agent device, as it was there.</param>
/// <param name="Name">Its name there; none for a device the previous remote no longer listed.</param>
/// <param name="SigningPublicKey">Its Ed25519 public key.</param>
public sealed record FormerDeviceKey(Guid PublicId, DeviceKind Kind, string? Name, byte[] SigningPublicKey)
{
    /// <summary>The most former devices a vault is created with.</summary>
    public const int MaximumCount = 1000;

    /// <summary>
    ///     Whether it has an identifier, a kind there is, a name of at most
    ///     <see cref="DeviceRegistration.MaximumNameLength" /> characters or none, and a 32-byte public key.
    /// </summary>
    public bool IsWithinBounds =>
        PublicId != Guid.Empty
        && Enum.IsDefined(Kind)
        && (Name is null || (!string.IsNullOrWhiteSpace(Name) && Name.Length <= DeviceRegistration.MaximumNameLength))
        && SigningPublicKey is { Length: DeviceRegistration.PublicKeyLength };
}
