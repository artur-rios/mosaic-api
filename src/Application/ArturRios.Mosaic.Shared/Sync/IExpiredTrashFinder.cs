namespace ArturRios.Mosaic.Shared.Sync;

/// <summary>
///     Finds the items the daily purge deletes (UC-53 step 1, FR-TR-06): those of every account in the Trash since before
///     a bound, page by page in the order of their keys, so a run walks them once however many there are.
/// </summary>
public interface IExpiredTrashFinder
{
    /// <summary>
    ///     At most <paramref name="count" /> items, of any account, put in the Trash before <paramref name="trashedBefore" />
    ///     and not deleted yet, whose keys come after <paramref name="after" /> (<c>0</c> for the first page), in key order.
    /// </summary>
    Task<IReadOnlyList<ExpiredItem>> FindAsync(DateTimeOffset trashedBefore, long after, int count,
        CancellationToken cancellationToken);
}

/// <summary>An item due to be purged.</summary>
/// <param name="Key">Its key in the database, which orders the pages: the next page starts after the last one's.</param>
/// <param name="AccountId">The account it belongs to.</param>
/// <param name="ItemId">The item, by its identifier.</param>
public sealed record ExpiredItem(long Key, Guid AccountId, Guid ItemId);
