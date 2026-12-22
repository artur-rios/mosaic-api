using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     A key sealed to a device (System Requirements Document §4.4, FR-VK-18, FR-DV-05): the vault key for a full device
///     paired from another one, or a project's content key for an agent device, one per project. Only the device opens
///     it; an agent device's projects are the content keys granted to it.
/// </summary>
/// <remarks>Its bytes are never logged (NFR-10).</remarks>
public class DeviceKeyGrant : Entity<long>
{
    public long DeviceId { get; set; }

    public Device Device { get; set; } = null!;

    public DeviceKeyGrantKind Kind { get; set; }

    /// <summary>The content key it holds, for <see cref="DeviceKeyGrantKind.ContentKey" />; unique per device.</summary>
    public long? ContentKeyId { get; set; }

    public ContentKey? ContentKey { get; set; }

    /// <summary>The key, sealed to the device's X25519 public key.</summary>
    public byte[] SealedKey { get; set; } = [];
}
