using System.Linq.Expressions;
using ArturRios.Mosaic.Domain.Entities;

namespace ArturRios.Mosaic.Domain.Sync;

/// <summary>
///     The rule of the daily purge (UC-53, FR-TR-06): an item put in the Trash more than the retention
///     (<c>MOSAIC_TRASH_RETENTION_DAYS</c>, 30 days) before the purge runs is deleted permanently, as a device's deletion
///     is (UC-52).
/// </summary>
/// <remarks>
///     Only instants are compared: a trash time carries the offset of the device that wrote it, and none of them matters.
///     An item put in the Trash exactly the retention before is kept until the next run; a millisecond more, and it goes.
///     <see cref="PermanentDeletion.Check" /> applies the same bound again when the item is deleted, so an item restored
///     after it was found (AF-01) is not.
/// </remarks>
public static class TrashPurge
{
    /// <summary>The instant the items to purge were put in the Trash before: <paramref name="retention" /> before now.</summary>
    public static DateTimeOffset Bound(DateTimeOffset now, TimeSpan retention) => now - retention;

    /// <summary>
    ///     Whether an item is due to be purged: it exists, and has been in the Trash since before <paramref name="bound" />.
    ///     An expression, so the database selects the items with it.
    /// </summary>
    public static Expression<Func<Item, bool>> Expired(DateTimeOffset bound) =>
        item => item.DeletedAt == null && item.TrashedAt != null && item.TrashedAt < bound;
}
