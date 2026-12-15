using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Data.Relational.Core.Transactions;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Storage;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Billing;

/// <inheritdoc cref="IEndedVaultDeleter" />
/// <remarks>
///     The records go through the account's own tables, as a closure's cascade would take them (UC-08): the items, whose
///     revisions go with them; the content keys, which take every key sealed to a device for them, the keys due to be
///     replaced and a pairing's keys; the envelopes; the vault key sealed to each device; the pairings; and a key
///     replacement's claim.
/// </remarks>
public class EndedVaultDeleter(
    IAsyncRepository<Account, long> accounts,
    IAsyncRepository<Subscription, long> subscriptions,
    IAsyncRepository<Item, long> items,
    IAsyncRepository<ContentKey, long> contentKeys,
    IAsyncRepository<VaultEnvelope, long> envelopes,
    IAsyncRepository<DeviceKeyGrant, long> grants,
    IAsyncRepository<Pairing, long> pairings,
    IAsyncRepository<KeyReplacementClaim, long> claims,
    IAsyncUnitOfWork unitOfWork,
    IAccountContentEraser contents,
    TimeProvider clock,
    ILogger<EndedVaultDeleter> logger) : IEndedVaultDeleter
{
    public async Task<VaultDeletionOutcome> DeleteAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var account = await accounts.Query().FirstOrDefaultAsync(x => x.PublicId == accountId, CancellationToken.None);

        if (account?.VaultDeletesAt is not { } due || due > now)
        {
            return VaultDeletionOutcome.NotDue;
        }

        var id = account.Id;
        var subscription = await subscriptions.Query().FirstOrDefaultAsync(x => x.AccountId == id, CancellationToken.None);

        if (subscription?.AcceptsUploads(now) == true)
        {
            logger.LogInformation("Kept a vault due to be deleted: its account subscribed again");

            return VaultDeletionOutcome.NotDue;
        }

        var failed = await DeleteRecordsAsync(account, subscription, now);

        if (failed.Count > 0)
        {
            if (failed.Contains(RelationalErrors.ConcurrencyMessage))
            {
                logger.LogInformation("Kept a vault due to be deleted: its account changed meanwhile, and the next run "
                                      + "decides again");
            }
            else
            {
                logger.LogError("Could not delete a vault whose subscription ended: {Errors}", failed);
            }

            return VaultDeletionOutcome.Unavailable;
        }

        return await EraseAsync(accountId) ? VaultDeletionOutcome.Deleted : VaultDeletionOutcome.ContentsLeft;
    }

    public async Task<bool> EraseLeftContentsAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var account = await accounts.Query().FirstOrDefaultAsync(x => x.PublicId == accountId, CancellationToken.None);

        if (account?.VaultDeletedAt is null)
        {
            return true;
        }

        var id = account.Id;
        var subscription = await subscriptions.Query().FirstOrDefaultAsync(x => x.AccountId == id, CancellationToken.None);

        // Subscribed again: an upload may be writing a content now, which erasing could take. What is left stays,
        // encrypted and named by no record.
        if (subscription?.AcceptsUploads(now) == true)
        {
            return true;
        }

        return await EraseAsync(accountId);
    }

    /// <summary>The records, in one transaction; the errors when it failed and nothing was deleted.</summary>
    private async Task<IReadOnlyCollection<string>> DeleteRecordsAsync(Account account, Subscription? subscription,
        DateTimeOffset now)
    {
        var id = account.Id;
        var itemIds = await items.Query().Where(x => x.AccountId == id).Select(x => x.Id).ToListAsync(CancellationToken.None);
        var keyIds = await contentKeys.Query().Where(x => x.AccountId == id).Select(x => x.Id)
            .ToListAsync(CancellationToken.None);
        var envelopeIds = await envelopes.Query().Where(x => x.AccountId == id).Select(x => x.Id)
            .ToListAsync(CancellationToken.None);
        var vaultKeyIds = await grants.Query()
            .Where(x => x.Device.AccountId == id && x.Kind == DeviceKeyGrantKind.VaultKey)
            .Select(x => x.Id)
            .ToListAsync(CancellationToken.None);
        var pairingIds = await pairings.Query().Where(x => x.AccountId == id).Select(x => x.Id)
            .ToListAsync(CancellationToken.None);
        var claimIds = await claims.Query().Where(x => x.AccountId == id).Select(x => x.Id)
            .ToListAsync(CancellationToken.None);

        IReadOnlyCollection<string> failed = [];

        void Check<T>(DataOutput<T> output)
        {
            if (output.Success)
            {
                return;
            }

            failed = [.. output.Errors];

            throw new VaultNotDeletedException();
        }

        var deleted = await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            if (subscription is not null)
            {
                // Saved under its concurrency token: a subscription saved since it was read rolls the deletion back.
                subscription.UpdatedAt = now;
                Check(await subscriptions.UpdateAsync(subscription, CancellationToken.None));
            }

            if (itemIds.Count > 0)
            {
                Check(await items.DeleteRangeAsync(itemIds, CancellationToken.None));
            }

            if (vaultKeyIds.Count > 0)
            {
                Check(await grants.DeleteRangeAsync(vaultKeyIds, CancellationToken.None));
            }

            if (pairingIds.Count > 0)
            {
                Check(await pairings.DeleteRangeAsync(pairingIds, CancellationToken.None));
            }

            if (claimIds.Count > 0)
            {
                Check(await claims.DeleteRangeAsync(claimIds, CancellationToken.None));
            }

            if (keyIds.Count > 0)
            {
                Check(await contentKeys.DeleteRangeAsync(keyIds, CancellationToken.None));
            }

            if (envelopeIds.Count > 0)
            {
                Check(await envelopes.DeleteRangeAsync(envelopeIds, CancellationToken.None));
            }

            account.StoredBytes = 0;
            account.VaultDeletesAt = null;
            account.VaultDeletedAt = now;
            Check(await accounts.UpdateAsync(account, CancellationToken.None));
        }, CancellationToken.None);

        if (deleted.Success)
        {
            logger.LogInformation("Deleted a vault whose subscription ended: {Items} items, {ContentKeys} content keys",
                itemIds.Count, keyIds.Count);

            return [];
        }

        return failed.Count > 0 ? failed : [.. deleted.Errors];
    }

    /// <summary>Erases the account's stored contents; false, logged by its kind, when the storage volume fails.</summary>
    private async Task<bool> EraseAsync(Guid accountId)
    {
        try
        {
            await contents.EraseAsync(accountId, CancellationToken.None);

            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not erase the stored contents of a deleted vault ({Failure}); the next run tries again",
                exception.GetType().Name);

            return false;
        }
    }

    /// <summary>Thrown inside the transaction so it rolls back.</summary>
    private sealed class VaultNotDeletedException : Exception;
}
