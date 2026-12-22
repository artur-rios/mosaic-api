using ArturRios.Mosaic.Domain.Entities;

namespace ArturRios.Mosaic.Domain.Sync;

/// <summary>
///     An item's revision as a device uploaded it (UC-15 step 2), its content already in the storage volume: what
///     <see cref="Account.StoreRevision" /> stores once the server's checks pass (step 3).
/// </summary>
/// <param name="ItemId">The item's identifier, made on the device.</param>
/// <param name="BaseRevision">The revision the change was based on; none for a new item (FR-SY-01).</param>
/// <param name="ContentKey">The content key it is encrypted with (FR-VK-16).</param>
/// <param name="Device">The device that uploaded and signed it.</param>
/// <param name="Signature">The device's Ed25519 signature, <see cref="SignatureLength" /> bytes (FR-SY-20).</param>
/// <param name="StorageKey">Where its encrypted content was written.</param>
/// <param name="Size">The size of its encrypted content, in bytes.</param>
/// <param name="TrashedAt">When the item was put in the Trash, as the revision says; none when it is not there.</param>
public sealed record NewRevision(
    Guid ItemId,
    long? BaseRevision,
    ContentKey ContentKey,
    Device Device,
    byte[] Signature,
    string StorageKey,
    long Size,
    DateTimeOffset? TrashedAt)
{
    /// <summary>An Ed25519 signature's length.</summary>
    public const int SignatureLength = 64;
}

/// <summary>A revision stored: the item it is now the current revision of, its number, and the content it replaced.</summary>
/// <param name="Item">The item, new or replaced.</param>
/// <param name="Number">The revision's number in the account's sequence.</param>
/// <param name="ReplacedStorageKey">The previous revision's content, to delete once this one is saved; none for a new item.</param>
public sealed record StoredRevision(Item Item, long Number, string? ReplacedStorageKey);
