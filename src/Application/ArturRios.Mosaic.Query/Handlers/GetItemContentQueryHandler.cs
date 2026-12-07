using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Storage;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Returns an item's current revision (UC-15 step 5): its encrypted content, open for streaming, and what the device
///     verifies it with before it applies it (FR-SY-21): the signing device, the signature, the content key and the base.
/// </summary>
/// <remarks>
///     <para>
///         An upload replaces an item's only revision and deletes the content it replaced (FR-SY-12), which may happen
///         between reading the revision and opening its content: the content is then gone, and the revision is read
///         again, up to <see cref="ReadAttempts" /> times. A content missing for any other reason is a fault of the
///         volume: the item is unavailable, and its metadata is not served without it. An item deleted permanently
///         (UC-52) has no revision left: it is not found, as one that never was.
///     </para>
///     <para>An agent device reads only its projects' items (FR-SY-22). Nothing is logged (NFR-10).</para>
/// </remarks>
public class GetItemContentQueryHandler(
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<Item, long> items,
    IAsyncReadOnlyRepository<DeviceKeyGrant, long> grants,
    IContentStorage storage)
    : IQueryHandlerAsync<GetItemContentQuery, ItemContentQueryOutput>
{
    /// <summary>How many times the item is read while uploads keep replacing its content under the read.</summary>
    public const int ReadAttempts = 3;

    public async Task<DataOutput<ItemContentQueryOutput?>> HandleAsync(GetItemContentQuery query,
        CancellationToken cancellationToken = default)
    {
        var output = DataOutput<ItemContentQueryOutput?>.New;

        var accountId = await accounts.Query()
            .Where(x => x.PublicId == query.AccountId)
            .Select(x => (long?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (accountId is not { } id)
        {
            return output.WithError(AccountMessages.AccountNotFound);
        }

        for (var attempt = 1; attempt <= ReadAttempts; attempt++)
        {
            var item = await items.Query()
                .Where(x => x.AccountId == id && x.PublicId == query.ItemId && x.DeletedAt == null)
                .Select(x => new
                {
                    x.ContentKeyId,
                    x.CurrentRevision,
                    x.Revision.BaseRevision,
                    ContentKey = x.ContentKey.PublicId,
                    Device = x.Revision.Device.PublicId,
                    x.Revision.Signature,
                    x.Revision.StorageKey,
                    x.TrashedAt,
                    x.Size
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (item is null)
            {
                return output.WithError(ItemMessages.ItemNotFound);
            }

            if (query.DeviceKind == DeviceKind.Agent
                && !(await GetChangesQueryHandler.ProjectKeysAsync(grants, id, query.DeviceId, cancellationToken))
                    .Contains(item.ContentKeyId))
            {
                return output.WithError(ItemMessages.AgentDeviceCannotRead);
            }

            var content = await storage.OpenReadAsync(item.StorageKey, cancellationToken);

            if (content is null)
            {
                continue;
            }

            return output
                .WithData(new ItemContentQueryOutput
                {
                    Id = query.ItemId,
                    Revision = item.CurrentRevision,
                    BaseRevision = item.BaseRevision,
                    ContentKeyId = item.ContentKey,
                    DeviceId = item.Device,
                    Signature = Convert.ToBase64String(item.Signature),
                    TrashedAt = item.TrashedAt,
                    Size = item.Size,
                    Content = content
                })
                .WithMessage(ItemMessages.ItemRead);
        }

        return output.WithError(ItemMessages.ContentUnavailable);
    }
}
