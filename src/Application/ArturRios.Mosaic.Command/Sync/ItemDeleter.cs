using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Storage;
using ArturRios.Mosaic.Shared.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Sync;

/// <summary>
///     Deletes an item in the Trash permanently (<see cref="IItemDeleter" />, UC-52 step 2, UC-53 step 2, FR-TR-04): its
///     content leaves the storage volume, its revision goes, the account's stored total drops by its size, and it stays as
///     a tombstone numbered in the account's sequence, announced as <c>ItemsChanged</c> (FR-SY-10).
/// </summary>
/// <remarks>
///     <para>
///         The content is erased before the database is saved: a content that cannot be erased refuses the deletion with
///         nothing changed, so it is asked for again later (UC-53 AF-02) and no unnamed content is left behind. A save
///         that fails after the content went leaves the item in the Trash without it until the deletion is asked for
///         again, which then succeeds.
///     </para>
///     <para>
///         The deletion is saved as an upload is, the account's next revision number a concurrency token: of a deletion
///         and an upload saving at once the second fails, is read again and decided anew, up to <see cref="SaveAttempts" />
///         times. A restoring saved first takes the item out of the Trash, and the deletion is refused (the restoring
///         wins); a deletion saved first makes the upload find the item gone.
///     </para>
///     <para>Nothing of the item, the account or the device is logged (NFR-10): the log says what was decided.</para>
/// </remarks>
public class ItemDeleter(
    IAsyncRepository<Account, long> accounts,
    IAsyncRepository<Item, long> items,
    IAsyncReadOnlyRepository<Device, long> devices,
    IContentStorage storage,
    ILiveConnections liveConnections,
    TimeProvider clock,
    ILogger<ItemDeleter> logger) : IItemDeleter
{
    /// <summary>How many times a deletion is saved while other saves of the account keep coming first.</summary>
    public const int SaveAttempts = 5;

    public async Task<ItemDeletion> DeleteAsync(ItemDeletionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var by = request.DeviceId is null ? "purge" : "device";

        for (var attempt = 1; attempt <= SaveAttempts; attempt++)
        {
            var account = await accounts.Query()
                .FirstOrDefaultAsync(x => x.PublicId == request.AccountId, CancellationToken.None);
            var item = account is null
                ? null
                : await items.Query()
                    .Include(x => x.Revision)
                    .FirstOrDefaultAsync(x => x.AccountId == account.Id && x.PublicId == request.ItemId,
                        CancellationToken.None);

            switch (PermanentDeletion.Check(item, request.TrashedBefore))
            {
                case DeletionRefusal.NotFound:
                    MosaicMetrics.ItemDeletion(by, "not-found");

                    return new ItemDeletion(ItemDeletionOutcome.NotFound);
                case DeletionRefusal.NotInTrash:
                    logger.LogInformation("Refused a permanent deletion of an item not in the Trash");
                    MosaicMetrics.ItemDeletion(by, "not-in-trash");

                    return new ItemDeletion(ItemDeletionOutcome.NotInTrash, item!.CurrentRevision);
            }

            if (!await EraseAsync(item!.Revision.StorageKey))
            {
                MosaicMetrics.ItemDeletion(by, "unavailable");

                return new ItemDeletion(ItemDeletionOutcome.Unavailable);
            }

            var undo = Undo.Of(account!, item);
            var deleted = account!.DeleteItem(item, clock.GetUtcNow());
            var saved = (await items.UpdateAsync(item, CancellationToken.None)).Errors;

            if (saved.Count == 0)
            {
                await AnnounceAsync(request, account, deleted);
                logger.LogInformation("Deleted an item permanently");
                MosaicMetrics.ItemDeletion(by, "deleted");

                return new ItemDeletion(ItemDeletionOutcome.Deleted, deleted.Number);
            }

            undo.Apply();

            if (!saved.Contains(RelationalErrors.ConcurrencyMessage))
            {
                logger.LogError("Could not save an item's permanent deletion: {Errors}", saved);

                break;
            }

            logger.LogWarning("Another save of the account came first; reading it again");
        }

        MosaicMetrics.ItemDeletion(by, "unavailable");

        return new ItemDeletion(ItemDeletionOutcome.Unavailable);
    }

    /// <summary>Erases the item's content; false, logged, when the storage volume fails.</summary>
    private async Task<bool> EraseAsync(string storageKey)
    {
        try
        {
            await storage.DeleteAsync(storageKey, CancellationToken.None);

            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not erase the content of an item being deleted ({Failure})",
                exception.GetType().Name);

            return false;
        }
    }

    /// <summary>
    ///     Tells every full device of the account but the one that asked, and the agent devices holding the item's content
    ///     key, that it has a new revision: its deletion, which they read from the change feed.
    /// </summary>
    private async Task AnnounceAsync(ItemDeletionRequest request, Account account, DeletedItem deleted)
    {
        var asking = request.DeviceId ?? Guid.Empty;
        var keyId = deleted.Item.ContentKeyId;
        var agents = await devices.Query()
            .Where(x => x.AccountId == account.Id && x.Kind == DeviceKind.Agent && x.PublicId != asking
                        && x.Session.EndedAt == null
                        && x.KeyGrants.Any(grant => grant.ContentKeyId == keyId))
            .Select(x => x.PublicId)
            .ToListAsync(CancellationToken.None);

        await liveConnections.ItemsChangedAsync(request.AccountId, asking,
            new ItemChange(request.ItemId, deleted.Number), agents, CancellationToken.None);
    }

    /// <summary>What a failed save puts back, so the account and the item read as they were before it.</summary>
    private sealed record Undo(
        Account Account,
        long NextRevision,
        long StoredBytes,
        Item Item,
        long CurrentRevision,
        long Size,
        DateTimeOffset? TrashedAt,
        DateTimeOffset UpdatedAt,
        Revision Revision)
    {
        public static Undo Of(Account account, Item item) => new(account, account.NextRevision, account.StoredBytes, item,
            item.CurrentRevision, item.Size, item.TrashedAt, item.UpdatedAt, item.Revision);

        public void Apply()
        {
            Account.NextRevision = NextRevision;
            Account.StoredBytes = StoredBytes;
            Item.CurrentRevision = CurrentRevision;
            Item.Size = Size;
            Item.TrashedAt = TrashedAt;
            Item.UpdatedAt = UpdatedAt;
            Item.DeletedAt = null;
            Item.Revision = Revision;
        }
    }
}
