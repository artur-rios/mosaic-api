using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     A key a pairing hands to its new device (System Requirements Document §4.8): the vault key for a full device, or
///     one chosen project's content key for an agent device. Named when the pairing opens, sealed to the new device when
///     the User approves, and granted to it when it claims (<see cref="DeviceKeyGrant" />).
/// </summary>
/// <remarks>Its bytes are never logged (NFR-10).</remarks>
public class PairingKey : Entity<long>
{
    public long PairingId { get; set; }

    public Pairing Pairing { get; set; } = null!;

    public DeviceKeyGrantKind Kind { get; set; }

    /// <summary>The project's content key, for an agent device; none for the vault key.</summary>
    public long? ContentKeyId { get; set; }

    public ContentKey? ContentKey { get; set; }

    /// <summary>The project's content key's public identifier, which the devices name it by; none for the vault key.</summary>
    public Guid? ContentKeyPublicId { get; set; }

    /// <summary>The key sealed to the new device once the User approved; none before, and none once it is granted.</summary>
    public byte[]? SealedKey { get; set; }
}
