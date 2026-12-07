using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Deletes an item in the Trash permanently at a device's request (UC-52 step 2, FR-TR-04): a full device's only
///     (AF-03, FR-SY-22), an item of its own account only (AF-02), through <see cref="IItemDeleter" />, which the daily
///     purge (UC-53) deletes with too.
/// </summary>
/// <remarks>
///     An item no longer in the Trash, restored first by another device, is refused with its current revision, the
///     restoring winning; one already deleted is not found, as one that never was. Nothing of the item is logged
///     (NFR-10).
/// </remarks>
public class DeleteItemCommandHandler(IItemDeleter deleter, ILogger<DeleteItemCommandHandler> logger)
    : ICommandHandlerAsync<DeleteItemCommand, DeleteItemCommandOutput>
{
    public async Task<DataOutput<DeleteItemCommandOutput?>> HandleAsync(DeleteItemCommand command,
        CancellationToken cancellationToken = default)
    {
        var answer = new DeleteItemCommandOutput { Id = command.ItemId };

        if (command.ItemId == Guid.Empty)
        {
            return Failure(answer, ItemMessages.ItemIdRequired);
        }

        if (AgentDeviceRules.CheckDeletion(command.DeviceKind) == AgentRefusal.Deletion)
        {
            logger.LogInformation("Refused an agent device's permanent deletion");
            MosaicMetrics.AgentDeviceRefused("item-deletion");

            return Failure(answer, ItemMessages.AgentDeviceCannotDelete);
        }

        // Not with the request's token: a deletion that has begun is saved or refused as one unit.
        var deletion = await deleter.DeleteAsync(
            new ItemDeletionRequest(command.AccountId, command.ItemId, command.DeviceId), CancellationToken.None);

        return deletion.Outcome switch
        {
            ItemDeletionOutcome.Deleted => DataOutput<DeleteItemCommandOutput?>.New
                .WithData(new DeleteItemCommandOutput { Id = command.ItemId, Revision = deletion.Revision })
                .WithMessage(ItemMessages.ItemDeletedPermanently),
            ItemDeletionOutcome.NotFound => Failure(answer, ItemMessages.ItemNotFound),
            ItemDeletionOutcome.NotInTrash => Failure(
                new DeleteItemCommandOutput { Id = command.ItemId, CurrentRevision = deletion.Revision },
                ItemMessages.ItemNotInTrash),
            _ => Failure(answer, ItemMessages.DeletionUnavailable)
        };
    }

    private static DataOutput<DeleteItemCommandOutput?> Failure(DeleteItemCommandOutput data, string error) =>
        DataOutput<DeleteItemCommandOutput?>.New.WithData(data).WithError(error);
}
