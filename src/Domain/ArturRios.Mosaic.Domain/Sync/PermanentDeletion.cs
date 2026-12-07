using ArturRios.Mosaic.Domain.Entities;

namespace ArturRios.Mosaic.Domain.Sync;

/// <summary>Why an item is not deleted permanently (UC-52, UC-53).</summary>
public enum DeletionRefusal
{
    /// <summary>Nothing: it may be deleted.</summary>
    None,

    /// <summary>The account has no such item, or it is deleted already (UC-52 AF-02).</summary>
    NotFound,

    /// <summary>
    ///     It is not in the Trash, or not since before the bound asked for: restored meanwhile, perhaps by another device,
    ///     whose restoring wins over a deletion that reaches the server after it.
    /// </summary>
    NotInTrash
}

/// <summary>
///     The rule of a permanent deletion (UC-52, UC-53, FR-TR-04, FR-TR-06): only an item in the Trash is deleted, so a
///     request that went astray, or one made before another device restored the item, never destroys an item in use.
/// </summary>
public static class PermanentDeletion
{
    /// <summary>
    ///     Whether <paramref name="item" /> may be deleted permanently: it exists, is not deleted already and is in the
    ///     Trash, put there before <paramref name="trashedBefore" /> when one is given (the purge's 30 days, UC-53).
    /// </summary>
    public static DeletionRefusal Check(Item? item, DateTimeOffset? trashedBefore = null)
    {
        if (item is null || item.DeletedAt is not null)
        {
            return DeletionRefusal.NotFound;
        }

        if (item.TrashedAt is not { } trashedAt || (trashedBefore is { } bound && trashedAt >= bound))
        {
            return DeletionRefusal.NotInTrash;
        }

        return DeletionRefusal.None;
    }
}

/// <summary>An item deleted permanently: its tombstone, the number its deletion took and the content to erase.</summary>
/// <param name="Item">The item, now a tombstone.</param>
/// <param name="Number">The revision number of its deletion, which the change feed and <c>ItemsChanged</c> carry.</param>
/// <param name="StorageKey">Where its last content was in the storage volume.</param>
public sealed record DeletedItem(Item Item, long Number, string StorageKey);
