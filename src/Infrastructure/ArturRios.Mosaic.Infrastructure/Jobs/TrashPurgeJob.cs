using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Mosaic.Shared.Jobs;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Jobs;

/// <summary>
///     Purges the Trash once a day (UC-53, FR-TR-06): every item of every account put there more than
///     <c>MOSAIC_TRASH_RETENTION_DAYS</c> (30) days before the run is deleted permanently, with its revision and stored
///     content, through <see cref="IItemDeleter" />, as a device's deletion is (UC-52): the account's stored total drops,
///     a tombstone stays in the change feed, and every device of the account is told.
/// </summary>
/// <remarks>
///     <para>
///         <b>Batches.</b> The items are found <see cref="BatchSize" /> at a time, each page after the last key seen, and
///         each is deleted in a dependency-injection scope of its own: a fresh database context, as a device's request
///         has, so a run of any size neither grows one context nor reads an account it changed from a stale copy.
///     </para>
///     <para>
///         <b>Restored meanwhile (AF-01).</b> Every deletion carries the run's bound, which the deleter checks again on
///         the item as it is when it deletes it, under the account's concurrency token: an item restored before that, even
///         after it was found, is out of the Trash or in it since after the bound, and stays.
///     </para>
///     <para>
///         <b>Failures (AF-02).</b> A content the storage volume cannot erase leaves its item as it was, and a deletion
///         that throws is caught: either is counted and logged, and the run goes on to the next item. The walk has passed
///         it, so it is tried again on the next run, which finds it still expired.
///     </para>
///     <para>
///         <b>Twice, or on two instances.</b> A run finds only what is still in the Trash, and a deletion that another
///         run saved first is found deleted when the deleter reads it again: nothing is deleted or announced twice, and
///         the later run counts it as skipped.
///     </para>
///     <para>
///         Nothing of an item or an account is logged (NFR-10): each run ends with one line of counts, at Warning when
///         something failed; the deletions themselves are counted by <c>mosaic.sync.deletions</c>, <c>by=purge</c>.
///     </para>
/// </remarks>
public sealed class TrashPurgeJob(
    IServiceScopeFactory scopes,
    TrashSettings settings,
    TimeProvider clock,
    ILogger<TrashPurgeJob> logger) : IDailyJob
{
    /// <summary>How many items one page holds: small enough to hold a page's keys in memory, large enough to read few.</summary>
    public const int BatchSize = 100;

    public string Name => "trash-purge";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var bound = TrashPurge.Bound(clock.GetUtcNow(), settings.Retention);
        var tally = new Tally();
        long after = 0;

        try
        {
            while (true)
            {
                var batch = await FindAsync(bound, after, cancellationToken);

                foreach (var item in batch)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    tally.Count(await DeleteAsync(item, bound));
                    after = item.Key;
                }

                if (batch.Count < BatchSize)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation(
                "Stopped purging the Trash: {Purged} purged, {Skipped} skipped, {Failed} failed, the rest left for the next run",
                tally.Purged, tally.Skipped, tally.Failed);

            throw;
        }

        logger.Log(tally.Failed > 0 ? LogLevel.Warning : LogLevel.Information,
            "Purged the Trash: {Purged} purged, {Skipped} skipped, {Failed} failed and left for the next run",
            tally.Purged, tally.Skipped, tally.Failed);
    }

    private async Task<IReadOnlyList<ExpiredItem>> FindAsync(DateTimeOffset bound, long after,
        CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();

        return await scope.ServiceProvider.GetRequiredService<IExpiredTrashFinder>()
            .FindAsync(bound, after, BatchSize, cancellationToken);
    }

    /// <summary>
    ///     Deletes one item for every device (no device asked), if it is still in the Trash since before the bound. A
    ///     deletion that has begun is never cancelled: it finishes or leaves the item as it was.
    /// </summary>
    private async Task<ItemDeletionOutcome> DeleteAsync(ExpiredItem item, DateTimeOffset bound)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var deletion = await scope.ServiceProvider.GetRequiredService<IItemDeleter>()
                .DeleteAsync(new ItemDeletionRequest(item.AccountId, item.ItemId, null, bound), CancellationToken.None);

            return deletion.Outcome;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The type alone: a message may quote what the database or the volume was given.
            logger.LogWarning("Could not purge an item ({Failure}); it is tried again on the next run",
                exception.GetType().Name);
            MosaicMetrics.ItemDeletion("purge", "unavailable");

            return ItemDeletionOutcome.Unavailable;
        }
    }

    private sealed class Tally
    {
        public int Purged { get; private set; }

        public int Skipped { get; private set; }

        public int Failed { get; private set; }

        public void Count(ItemDeletionOutcome outcome)
        {
            switch (outcome)
            {
                case ItemDeletionOutcome.Deleted:
                    Purged++;

                    break;
                case ItemDeletionOutcome.Unavailable:
                    Failed++;

                    break;
                default:
                    Skipped++;

                    break;
            }
        }
    }
}
