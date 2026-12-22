using ArturRios.Data.Relational.Core.Entities;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     An item's current revision (System Requirements Document §4.7): where its encrypted content is in the storage
///     volume, the device that uploaded it, the revision it was based on and the device's Ed25519 signature over them
///     (FR-SY-20), which the other devices check (FR-SY-21). Only the current one is kept (FR-SY-12): a new revision
///     replaces this row's values.
/// </summary>
/// <remarks>Its signature is never logged (NFR-10).</remarks>
public class Revision : Entity<long>
{
    public long ItemId { get; set; }

    public Item Item { get; set; } = null!;

    /// <summary>Its number in the account's sequence: the item's current revision.</summary>
    public long Number { get; set; }

    /// <summary>The revision it was based on, which its signature covers; none for an item's first revision.</summary>
    public long? BaseRevision { get; set; }

    /// <summary>Where its encrypted content is in the storage volume.</summary>
    public string StorageKey { get; set; } = string.Empty;

    /// <summary>The device that uploaded and signed it.</summary>
    public long DeviceId { get; set; }

    public Device Device { get; set; } = null!;

    /// <summary>The device's Ed25519 signature (FR-SY-20).</summary>
    public byte[] Signature { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; }
}
