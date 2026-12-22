using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Data.Relational.Core.Transactions;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Keys;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Retires a replaced content key (UC-59 step 5, FR-VK-19) once nothing the vault keeps is encrypted with it: its
///     wrapped bytes are erased, the keys sealed of it to agent devices are deleted, and it is no longer due. The row stays,
///     so the tombstones of items it once encrypted still name it.
/// </summary>
/// <remarks>
///     <para>
///         Only the full device holding the replacement's claim retires keys, and only a key with a successor: a replaced
///         key takes no upload, so once no item kept names it none can name it later. An item is kept until it is deleted
///         permanently, in the Trash included; its history entries, comments and conflict copies are items of their own,
///         and count the same. While one is left the key is in use, and stays.
///     </para>
///     <para>Retiring is idempotent: a key retired already answers so, and nothing changes.</para>
/// </remarks>
public class RetireContentKeyCommandHandler(
    IAsyncReadOnlyRepository<Device, long> devices,
    IAsyncReadOnlyRepository<KeyReplacementClaim, long> claims,
    IAsyncRepository<ContentKey, long> contentKeys,
    IAsyncReadOnlyRepository<Item, long> items,
    IAsyncRepository<DeviceKeyGrant, long> grants,
    IAsyncRepository<PendingKeyReplacement, long> pending,
    IAsyncUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<RetireContentKeyCommandHandler> logger)
    : ICommandHandlerAsync<RetireContentKeyCommand, RetireContentKeyCommandOutput>
{
    public async Task<DataOutput<RetireContentKeyCommandOutput?>> HandleAsync(RetireContentKeyCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("key-retirement");

            return Failure(VaultMessages.AgentDeviceCannotReplaceKeys);
        }

        if (!Guid.TryParseExact(command.Id, "D", out var keyId))
        {
            return Failure(VaultMessages.ContentKeyNotFound);
        }

        // Not with the request's token: a retirement that has begun is saved or refused as one unit.
        var caller = await KeyReplacementAccess.CallerAsync(devices, command.AccountId, command.DeviceId,
            CancellationToken.None);

        if (caller is null)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        var key = await contentKeys.Query()
            .FirstOrDefaultAsync(x => x.AccountId == caller.AccountId && x.PublicId == keyId, CancellationToken.None);

        if (key is null)
        {
            return Failure(VaultMessages.ContentKeyNotFound);
        }

        if (!key.IsLive)
        {
            return Retired(key, false);
        }

        var now = clock.GetUtcNow();

        if (!await KeyReplacementAccess.HoldsClaimAsync(claims, caller, now, CancellationToken.None))
        {
            return Failure(VaultMessages.KeyReplacementNotClaimed);
        }

        if (key.ReplacedAt is null)
        {
            return Failure(VaultMessages.ContentKeyNotReplaced);
        }

        if (await items.Query().AnyAsync(x => x.ContentKeyId == key.Id && x.DeletedAt == null, CancellationToken.None))
        {
            logger.LogInformation("Refused to retire a content key: an item kept is still encrypted with it");

            return Failure(VaultMessages.ContentKeyInUse);
        }

        var held = await grants.Query().Where(x => x.ContentKeyId == key.Id).ToListAsync(CancellationToken.None);
        var due = await pending.Query().Where(x => x.ContentKeyId == key.Id).ToListAsync(CancellationToken.None);
        string[] failed = [];

        var saved = await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            key.Retire(now);
            var retired = await contentKeys.UpdateAsync(key, CancellationToken.None);
            var released = retired.Success && held.Count > 0
                ? await grants.DeleteRangeAsync(held.Select(x => x.Id), CancellationToken.None)
                : null;
            var cleared = retired.Success && released is not { Success: false } && due.Count > 0
                ? await pending.DeleteRangeAsync(due.Select(x => x.Id), CancellationToken.None)
                : null;

            if (!retired.Success || released is { Success: false } || cleared is { Success: false })
            {
                failed = [.. retired.Errors, .. released?.Errors ?? [], .. cleared?.Errors ?? []];

                throw new KeyNotRetiredException();
            }
        }, CancellationToken.None);

        if (!saved.Success)
        {
            logger.LogError("Could not retire a content key: {Errors}", failed.Length > 0 ? failed : saved.Errors);

            return Failure(failed.Contains(RelationalErrors.ConcurrencyMessage)
                ? VaultMessages.ContentKeyInUse
                : VaultMessages.KeyReplacementUnavailable);
        }

        logger.LogInformation("Retired a content key");

        return Retired(key, true);
    }

    private static DataOutput<RetireContentKeyCommandOutput?> Retired(ContentKey key, bool now) =>
        DataOutput<RetireContentKeyCommandOutput?>.New
            .WithData(new RetireContentKeyCommandOutput { Id = key.PublicId, Retired = now })
            .WithMessage(VaultMessages.ContentKeyRetired);

    private static DataOutput<RetireContentKeyCommandOutput?> Failure(params string[] errors) =>
        DataOutput<RetireContentKeyCommandOutput?>.New.WithErrors(errors);

    /// <summary>Thrown inside the transaction so it rolls back.</summary>
    private sealed class KeyNotRetiredException : Exception;
}
