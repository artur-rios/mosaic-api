namespace ArturRios.Mosaic.Domain.Enums;

/// <summary>
///     Where a pairing is in its life (System Requirements Document §4.8, Use Case Specification Document §4.3): open
///     with its code shown, requested by a new device, approved with the keys sealed to it, claimed once, or closed by a
///     decline or by its lifetime passing. A pairing is used once (FR-VK-10).
/// </summary>
public enum PairingStatus
{
    /// <summary>The unlocked full device shows the QR code and the code; no device has asked yet.</summary>
    Open = 1,

    /// <summary>A new device sent its public keys; the User decides on the device that opened it.</summary>
    Requested = 2,

    /// <summary>The User approved: the keys sealed to the new device wait for its claim.</summary>
    Approved = 3,

    /// <summary>The new device claimed its keys and its session: the pairing is used.</summary>
    Claimed = 4,

    /// <summary>The User declined on the device that opened it, or closed it before any device asked (UC-11 AF-03).</summary>
    Declined = 5,

    /// <summary>Its lifetime passed before it was claimed (UC-11 AF-01).</summary>
    Expired = 6
}
