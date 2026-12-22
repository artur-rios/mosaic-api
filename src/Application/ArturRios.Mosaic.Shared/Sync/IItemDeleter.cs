namespace ArturRios.Mosaic.Shared.Sync;

/// <summary>
///     Deletes an item in the Trash permanently (System Requirements Document §8, FR-TR-04): the one way an item leaves
///     the server, on a device's request (UC-52) and by the daily purge (UC-53, FR-TR-06), so both delete alike.
/// </summary>
/// <remarks>
///     <para>
///         The item's encrypted content is erased from the storage volume first, then its revision goes and the account's
///         stored total drops by its size; the item stays as a tombstone that takes the account's next revision number, so
///         the change feed tells every device it is gone, those offline now included (FR-SY-09), and the devices that may
///         receive it are told <c>ItemsChanged</c> with that number (FR-SY-10, FR-SY-22).
///     </para>
///     <para>
///         Only an item in the Trash is deleted (<c>PermanentDeletion.Check</c>): one restored first, by another device
///         perhaps, stays, its restoring winning. A content that cannot be erased leaves everything as it was, to be
///         deleted again later (UC-53 AF-02). Nothing of the item is logged (NFR-10).
///     </para>
/// </remarks>
public interface IItemDeleter
{
    /// <summary>Deletes the item <paramref name="request" /> names, if it is in the Trash; never throws for a refusal.</summary>
    Task<ItemDeletion> DeleteAsync(ItemDeletionRequest request, CancellationToken cancellationToken);
}

/// <summary>A permanent deletion asked for.</summary>
/// <param name="AccountId">The account the item belongs to: an item of another account is not found (UC-52 AF-02).</param>
/// <param name="ItemId">The item, by its identifier.</param>
/// <param name="DeviceId">
///     The device asking, which is not told <c>ItemsChanged</c> for its own deletion; none for the purge, whose deletions
///     every device is told of.
/// </param>
/// <param name="TrashedBefore">
///     When given, only an item put in the Trash before it is deleted: the purge's 30 days (UC-53), which an item restored
///     and deleted again since does not meet.
/// </param>
public sealed record ItemDeletionRequest(
    Guid AccountId,
    Guid ItemId,
    Guid? DeviceId = null,
    DateTimeOffset? TrashedBefore = null);

/// <summary>What became of a permanent deletion.</summary>
public enum ItemDeletionOutcome
{
    /// <summary>The item is deleted, its tombstone numbered <see cref="ItemDeletion.Revision" />.</summary>
    Deleted,

    /// <summary>The account has no such item, or it is deleted already.</summary>
    NotFound,

    /// <summary>It is not in the Trash (or not since before the bound): its current revision is <see cref="ItemDeletion.Revision" />.</summary>
    NotInTrash,

    /// <summary>It cannot be deleted now (the storage volume or the database failed): nothing changed.</summary>
    Unavailable
}

/// <summary>A permanent deletion's outcome, with the revision number it concerns when there is one.</summary>
public sealed record ItemDeletion(ItemDeletionOutcome Outcome, long? Revision = null);
