using ArturRios.Billing;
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
///     Ends the subscriptions that are over (UC-76 step 1, FR-BL-09), each through <see cref="ISubscriptionEnder" />, so
///     their accounts stop syncing and their vault's retention starts from that end: the grants past their end date
///     (<see cref="Subscription.IsPastEnd" />), by the server's clock; and the paid subscriptions cancelled, past due or
///     unpaid whose end the payment provider never told of, a day after their period's end, once the provider answers
///     that it ended them (FR-BL-16). Each subscription is handled in a scope of its own.
/// </summary>
/// <remarks>
///     <para>
///         A paid subscription ends when the provider says so (UC-75): its event normally does, and this job only reads
///         back one whose event never arrived. A cancelled one ends at the end of its period; a past-due or unpaid one at
///         the run, so its vault still gets its whole retention (<see cref="Subscription.EndAsProviderEnded" />). One the
///         provider says has not ended is left as it is, with a warning for the operator; one the provider cannot be asked
///         about now is asked again on the next run. An active one is never read back. Running twice, or on two
///         instances, ends nothing twice.
///     </para>
///     <para>
///         A failure is logged and tried again on the next run; the others go on. Nothing of a subscription or an account
///         is logged (NFR-10): the run ends with counts.
///     </para>
/// </remarks>
public sealed class SubscriptionEndJob(
    IServiceScopeFactory scopes,
    IBillingProvider provider,
    TimeProvider clock,
    ILogger<SubscriptionEndJob> logger) : IDailyJob
{
    /// <summary>
    ///     How long after its period's end a cancelled, past-due or unpaid paid subscription waits for the provider's
    ///     event.
    /// </summary>
    public static readonly TimeSpan EventGrace = TimeSpan.FromDays(1);

    public string Name => "subscription-end";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await EndGrantsAsync(cancellationToken);
        await EndProviderEndedAsync(cancellationToken);
    }

    private async Task EndGrantsAsync(CancellationToken cancellationToken)
    {
        List<Guid> due;
        var now = clock.GetUtcNow();

        await using (var scope = scopes.CreateAsyncScope())
        {
            // Few rows: the active grants. Which are past their end is the entity's rule.
            var candidates = await scope.ServiceProvider.GetRequiredService<IAsyncReadOnlyRepository<Subscription, long>>()
                .Query()
                .Include(x => x.Account)
                .Where(x => x.Status == SubscriptionStatus.Active && x.Source == SubscriptionSource.Grant)
                .ToListAsync(cancellationToken);

            due = [.. candidates.Where(x => x.IsPastEnd(now)).Select(x => x.Account.PublicId)];
        }

        var (ended, failed) = await EndEachAsync(due, (ender, accountId) => ender.EndAsync(accountId, CancellationToken.None),
            cancellationToken);

        logger.Log(failed > 0 ? LogLevel.Warning : LogLevel.Information,
            "Ended grants past their end: {Ended} ended, {Skipped} skipped, {Failed} left for the next run",
            ended, due.Count - ended - failed, failed);
    }

    private async Task EndProviderEndedAsync(CancellationToken cancellationToken)
    {
        List<(Guid AccountId, string SubscriptionId, SubscriptionStatus Status)> overdue;
        var cutoff = clock.GetUtcNow() - EventGrace;

        await using (var scope = scopes.CreateAsyncScope())
        {
            overdue = [.. (await scope.ServiceProvider.GetRequiredService<IAsyncReadOnlyRepository<Subscription, long>>()
                    .Query()
                    .Where(x => x.Source == SubscriptionSource.Paid
                                && (x.Status == SubscriptionStatus.Cancelled || x.Status == SubscriptionStatus.PastDue
                                                                             || x.Status == SubscriptionStatus.Unpaid)
                                && x.ProviderSubscriptionId != null
                                && (x.CurrentPeriodEndsAt == null || x.CurrentPeriodEndsAt < cutoff))
                    .Select(x => new { x.Account.PublicId, x.ProviderSubscriptionId, x.Status })
                    .ToListAsync(cancellationToken))
                .Select(x => (x.PublicId, x.ProviderSubscriptionId!, x.Status))];
        }

        List<Guid> confirmed = [];
        Dictionary<SubscriptionStatus, int> running = [];
        var unreachable = 0;

        foreach (var (accountId, subscriptionId, status) in overdue)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var state = await provider.GetSubscriptionStateAsync(subscriptionId, CancellationToken.None);

            switch (state)
            {
                case { Outcome: BillingOutcomes.Ok, Value: SubscriptionCancellationStates.Canceled }:
                    confirmed.Add(accountId);

                    break;
                case { Outcome: BillingOutcomes.Ok }:
                    running[status] = running.GetValueOrDefault(status) + 1;

                    break;
                default:
                    unreachable++;

                    break;
            }
        }

        if (running.Count > 0)
        {
            logger.LogWarning("Subscriptions a day past their period's end that the provider has not ended: "
                              + "{Cancelled} cancelled, {PastDue} past due, {Unpaid} unpaid; they are left as they are",
                running.GetValueOrDefault(SubscriptionStatus.Cancelled),
                running.GetValueOrDefault(SubscriptionStatus.PastDue),
                running.GetValueOrDefault(SubscriptionStatus.Unpaid));
        }

        var (ended, failed) = await EndEachAsync(confirmed,
            (ender, accountId) => ender.EndAsProviderEndedAsync(accountId, CancellationToken.None), cancellationToken);

        logger.Log(failed + unreachable > 0 ? LogLevel.Warning : LogLevel.Information,
            "Ended cancelled, past-due and unpaid subscriptions the provider ended: {Ended} ended, {Skipped} skipped, "
            + "{Failed} left for the next run", ended, overdue.Count - ended - failed - unreachable,
            failed + unreachable);
    }

    /// <summary>Ends each account's subscription by <paramref name="end" />, each in a scope of its own.</summary>
    private async Task<(int Ended, int Failed)> EndEachAsync(IEnumerable<Guid> accountIds,
        Func<ISubscriptionEnder, Guid, Task<SubscriptionEndOutcome>> end, CancellationToken cancellationToken)
    {
        var ended = 0;
        var failed = 0;

        foreach (var accountId in accountIds)
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (await EndAsync(accountId, end))
            {
                case SubscriptionEndOutcome.Ended:
                    ended++;

                    break;
                case SubscriptionEndOutcome.Unavailable:
                    failed++;

                    break;
            }
        }

        return (ended, failed);
    }

    private async Task<SubscriptionEndOutcome> EndAsync(Guid accountId,
        Func<ISubscriptionEnder, Guid, Task<SubscriptionEndOutcome>> end)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();

            return await end(scope.ServiceProvider.GetRequiredService<ISubscriptionEnder>(), accountId);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The type alone: a message may quote what the database was given.
            logger.LogWarning("Could not end a subscription ({Failure})", exception.GetType().Name);

            return SubscriptionEndOutcome.Unavailable;
        }
    }
}
