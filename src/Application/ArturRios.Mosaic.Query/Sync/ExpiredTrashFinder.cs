using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Mosaic.Shared.Sync;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Query.Sync;

/// <summary>
///     Finds the items the daily purge deletes (<see cref="IExpiredTrashFinder" />, UC-53 step 1): every account's items
///     in the Trash since before the bound, by <see cref="TrashPurge.Expired" />, in the order of their keys.
/// </summary>
/// <remarks>
///     The pages follow the key, not an offset: an item deleted from an earlier page, or put in the Trash meanwhile,
///     never makes the walk skip another. Only the items in the Trash are indexed for it (<c>ix_item_in_trash</c>), so a
///     run reads those, never the whole table. Nothing is logged.
/// </remarks>
public class ExpiredTrashFinder(IAsyncReadOnlyRepository<Item, long> items) : IExpiredTrashFinder
{
    public async Task<IReadOnlyList<ExpiredItem>> FindAsync(DateTimeOffset trashedBefore, long after, int count,
        CancellationToken cancellationToken) =>
        await items.Query()
            .Where(TrashPurge.Expired(trashedBefore))
            .Where(x => x.Id > after)
            .OrderBy(x => x.Id)
            .Take(count)
            .Select(x => new ExpiredItem(x.Id, x.Account.PublicId, x.PublicId))
            .ToListAsync(cancellationToken);
}
