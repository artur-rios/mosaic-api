using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Jobs;

/// <summary>
///     Deletes the vaults kept <c>MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS</c> (30) days after their subscription ended
///     (UC-76 step 3, FR-BL-09): every account whose deletion date has passed, through <see cref="IEndedVaultDeleter" />,
///     each in a scope of its own, which checks again that the date stands and that no new subscription is live. Then it
///     erases again what an earlier run could not erase of the vaults it deleted.
/// </summary>
/// <remarks>
///     <para>
///         It runs after <see cref="SubscriptionEndJob" />, which dates the vaults. A day the server was down is caught up
///         on the next run, which takes every date that has passed. Running twice, or on two instances, deletes nothing
///         twice: a deleted vault's account has no date left.
///     </para>
///     <para>
///         An account closed meanwhile (UC-76 AF-03) was deleted at once (UC-08), so it is not found. Nothing of an
///         account is logged (NFR-10): the run ends with counts.
///     </para>
/// </remarks>
public sealed class EndedVaultDeletionJob(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<EndedVaultDeletionJob> logger) : IDailyJob
{
    public string Name => "ended-vault-deletion";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        List<Guid> due;
        List<Guid> left;

        await using (var scope = scopes.CreateAsyncScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<IAsyncReadOnlyRepository<Account, long>>();
            due = await accounts.Query()
                .Where(x => x.VaultDeletesAt != null && x.VaultDeletesAt <= now)
                .Select(x => x.PublicId)
                .ToListAsync(cancellationToken);
            left = await accounts.Query()
                .Where(x => x.VaultDeletedAt != null && x.Subscription != null
                                                     && x.Subscription.Status == SubscriptionStatus.Ended)
                .Select(x => x.PublicId)
                .ToListAsync(cancellationToken);
        }

        var deleted = 0;
        var contentsLeft = 0;
        var failed = 0;

        foreach (var accountId in due)
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (await DeleteAsync(accountId))
            {
                case VaultDeletionOutcome.Deleted:
                    deleted++;

                    break;
                case VaultDeletionOutcome.ContentsLeft:
                    deleted++;
                    contentsLeft++;

                    break;
                case VaultDeletionOutcome.Unavailable:
                    failed++;

                    break;
            }
        }

        var erasedAgain = 0;

        foreach (var accountId in left.Except(due))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await EraseAsync(accountId))
            {
                erasedAgain++;
            }
            else
            {
                contentsLeft++;
            }
        }

        logger.Log(failed > 0 || contentsLeft > 0 ? LogLevel.Warning : LogLevel.Information,
            "Deleted the vaults kept after their subscription ended: {Deleted} deleted, {Skipped} skipped, {Failed} left "
            + "for the next run, {ContentsLeft} with contents to erase on the next run",
            deleted, due.Count - deleted - failed, failed, contentsLeft);
        logger.LogDebug("Erased again what earlier runs left of {Count} deleted vaults", erasedAgain);
    }

    private async Task<VaultDeletionOutcome> DeleteAsync(Guid accountId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();

            return await scope.ServiceProvider.GetRequiredService<IEndedVaultDeleter>()
                .DeleteAsync(accountId, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The type alone: a message may quote what the database was given.
            logger.LogWarning("Could not delete a vault whose subscription ended ({Failure})", exception.GetType().Name);

            return VaultDeletionOutcome.Unavailable;
        }
    }

    private async Task<bool> EraseAsync(Guid accountId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();

            return await scope.ServiceProvider.GetRequiredService<IEndedVaultDeleter>()
                .EraseLeftContentsAsync(accountId, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not erase what was left of a deleted vault ({Failure})", exception.GetType().Name);

            return false;
        }
    }
}
