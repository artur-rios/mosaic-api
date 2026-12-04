using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Accounts;

/// <summary>
///     What a device says about itself when it signs in (FR-AC-09): its name, platform, client and kind, and the
///     public halves of its keys. The private halves never leave the device.
/// </summary>
/// <param name="Name">Shown in the device list; blank names the device after its platform.</param>
/// <param name="Platform">Where it runs.</param>
/// <param name="Client">The app or the CLI.</param>
/// <param name="Kind">A full device or an agent device; only the CLI can be an agent.</param>
/// <param name="EncryptionPublicKey">Its X25519 public key, to which keys are sealed.</param>
/// <param name="SigningPublicKey">Its Ed25519 public key, which checks the signatures of its changes.</param>
public sealed record DeviceRegistration(
    string? Name,
    DevicePlatform Platform,
    DeviceClient Client,
    DeviceKind Kind,
    byte[] EncryptionPublicKey,
    byte[] SigningPublicKey)
{
    /// <summary>The longest name a device may have (§4.5).</summary>
    public const int MaximumNameLength = 100;

    /// <summary>The length of an X25519 and of an Ed25519 public key.</summary>
    public const int PublicKeyLength = 32;
}

/// <summary>A new device session's renewal token, as the server keeps it: its hash and when it stops working.</summary>
/// <param name="TokenHash">The SHA-256 of the renewal token; the token itself is never stored.</param>
/// <param name="ExpiresAt">When the renewal token stops working.</param>
public sealed record RenewalGrant(byte[] TokenHash, DateTimeOffset ExpiresAt);
