using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Returns a page of the change feed (UC-15 step 5, AF-02, AF-03; FR-SY-09, FR-SY-11): the account's items whose
///     current revision is newer than the cursor, in revision order, so a device that was offline catches up page by page
///     from the last revision it saw.
/// </summary>
/// <remarks>
///     <para>
///         Revision numbers are the account's own, and uploads save in their numbers' order (the upload's account
///         concurrency token): a page read after an upload saved never misses a smaller number saved later. An item
///         changed twice since the cursor appears once, at its current revision, which is all a device needs: Mosaic keeps
///         no history (FR-SY-12). An item deleted permanently stays listed at its deletion's number (UC-52, UC-53), so a
///         device that was offline learns that it is gone.
///     </para>
///     <para>
///         An agent device receives only the items encrypted with a content key sealed to it (FR-SY-22, System Requirements
///         Document §7). Nothing is logged: the feed names no content, but its identifiers are the vault's.
///     </para>
/// </remarks>
public class GetChangesQueryHandler(
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<Item, long> items,
    IAsyncReadOnlyRepository<DeviceKeyGrant, long> grants)
    : IQueryHandlerAsync<GetChangesQuery, ChangesQueryOutput>
{
    public async Task<DataOutput<ChangesQueryOutput?>> HandleAsync(GetChangesQuery query,
        CancellationToken cancellationToken = default)
    {
        var output = DataOutput<ChangesQueryOutput?>.New;

        if (query.Since < 0)
        {
            return output.WithError(ItemMessages.SinceInvalid);
        }

        if (query.Limit is < 1 or > GetChangesQuery.MaximumLimit)
        {
            return output.WithError(ItemMessages.LimitInvalid);
        }

        var account = await accounts.Query()
            .Where(x => x.PublicId == query.AccountId)
            .Select(x => new { x.Id, x.VaultDeletedAt })
            .FirstOrDefaultAsync(cancellationToken);

        if (account is null)
        {
            return output.WithError(AccountMessages.AccountNotFound);
        }

        // Deleted after its subscription ended (UC-76 step 3): nothing to sync until a device uploads it again.
        if (account.VaultDeletedAt is { } deletedAt)
        {
            return output.WithData(new ChangesQueryOutput { VaultDeletedAt = deletedAt })
                .WithError(VaultMessages.VaultDeleted);
        }

        var id = account.Id;

        var changed = items.Query().Where(x => x.AccountId == id && x.CurrentRevision > query.Since);

        if (query.DeviceKind == DeviceKind.Agent)
        {
            var projects = await ProjectKeysAsync(grants, id, query.DeviceId, cancellationToken);
            changed = changed.Where(x => projects.Contains(x.ContentKeyId));
        }

        var page = await changed
            .OrderBy(x => x.CurrentRevision)
            .Take(query.Limit + 1)
            .Select(x => new ItemChangeOutput
            {
                Id = x.PublicId,
                Revision = x.CurrentRevision,
                ContentKeyId = x.ContentKey.PublicId,
                Size = x.Size,
                TrashedAt = x.TrashedAt,
                UpdatedAt = x.UpdatedAt,
                DeletedAt = x.DeletedAt
            })
            .ToListAsync(cancellationToken);

        var more = page.Count > query.Limit;
        List<ItemChangeOutput> changes = [.. page.Take(query.Limit)];

        return output
            .WithData(new ChangesQueryOutput
            {
                Changes = changes,
                Cursor = changes.Count == 0 ? query.Since : changes[^1].Revision,
                More = more
            })
            .WithMessage(ItemMessages.ChangesRead);
    }

    /// <summary>The content keys sealed to the agent device <paramref name="deviceId" />: its projects'.</summary>
    internal static async Task<List<long>> ProjectKeysAsync(IAsyncReadOnlyRepository<DeviceKeyGrant, long> grants,
        long accountId, Guid deviceId, CancellationToken cancellationToken) =>
        await grants.Query()
            .Where(x => x.Device.PublicId == deviceId && x.Device.AccountId == accountId
                                                      && x.Kind == DeviceKeyGrantKind.ContentKey && x.ContentKeyId != null)
            .Select(x => x.ContentKeyId!.Value)
            .ToListAsync(cancellationToken);
}
