using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Data.Relational.Core.Transactions;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Billing;

/// <inheritdoc cref="ISubscriptionEnder" />
public class SubscriptionEnder(
    IAsyncRepository<Account, long> accounts,
    IAsyncRepository<Subscription, long> subscriptions,
    IAsyncUnitOfWork unitOfWork,
    SubscriptionSettings settings,
    ILiveConnections liveConnections,
    TimeProvider clock,
    ILogger<SubscriptionEnder> logger) : ISubscriptionEnder
{
    /// <summary>How many times the end is saved while events of the subscription keep being saved first.</summary>
    public const int SaveAttempts = 3;

    public Task<SubscriptionEndOutcome> EndAsync(Guid accountId, CancellationToken cancellationToken) =>
        EndAsync(accountId, (subscription, account, now) =>
            subscription.EndPastItsEnd(account, now, settings.VaultRetention));

    public Task<SubscriptionEndOutcome> EndAsProviderEndedAsync(Guid accountId, CancellationToken cancellationToken) =>
        EndAsync(accountId, (subscription, account, now) =>
            subscription.EndAsProviderEnded(account, now, settings.VaultRetention));

    /// <summary>Ends the account's subscription when <paramref name="end" /> ends it, read afresh on each attempt.</summary>
    private async Task<SubscriptionEndOutcome> EndAsync(Guid accountId,
        Func<Subscription, Account, DateTimeOffset, bool> end)
    {
        for (var attempt = 1; attempt <= SaveAttempts; attempt++)
        {
            // Read afresh each time: a failed save leaves nothing of what it changed in the context.
            var account = await accounts.Query()
                .FirstOrDefaultAsync(x => x.PublicId == accountId, CancellationToken.None);
            var subscription = account is null
                ? null
                : await subscriptions.Query().FirstOrDefaultAsync(x => x.AccountId == account.Id, CancellationToken.None);
            var now = clock.GetUtcNow();

            if (account is null || subscription is null || !end(subscription, account, now))
            {
                return SubscriptionEndOutcome.NotDue;
            }

            var failed = await SaveAsync(account, subscription);

            if (failed.Count == 0)
            {
                await liveConnections.SubscriptionChangedAsync(accountId,
                    SubscriptionView.Of(subscription, now, account.StoredBytes, settings.DowngradeWarning),
                    CancellationToken.None);

                return SubscriptionEndOutcome.Ended;
            }

            if (!failed.Contains(RelationalErrors.ConcurrencyMessage))
            {
                logger.LogError("Could not save the end of a subscription: {Errors}", failed);

                return SubscriptionEndOutcome.Unavailable;
            }

            logger.LogInformation("A subscription changed while it was being ended; reading it again");
        }

        return SubscriptionEndOutcome.Unavailable;
    }

    /// <summary>Saves the subscription and the account's deletion date in one transaction; the errors when it failed.</summary>
    private async Task<IReadOnlyCollection<string>> SaveAsync(Account account, Subscription subscription)
    {
        IReadOnlyCollection<string> failed = [];

        void Check<T>(DataOutput<T> output)
        {
            if (output.Success)
            {
                return;
            }

            failed = [.. output.Errors];

            throw new EndNotSavedException();
        }

        var saved = await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            Check(await subscriptions.UpdateAsync(subscription, CancellationToken.None));
            Check(await accounts.UpdateAsync(account, CancellationToken.None));
        }, CancellationToken.None);

        return saved.Success ? [] : failed.Count > 0 ? failed : [.. saved.Errors];
    }

    /// <summary>Thrown inside the transaction so it rolls back.</summary>
    private sealed class EndNotSavedException : Exception;
}
