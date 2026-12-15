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
///     Ends the subscriptions that are past their end (UC-76 step 1, FR-BL-09): cancelled past the end of their period
///     paid, or grants past their end date (<see cref="Subscription.IsPastEnd" />), each through
///     <see cref="ISubscriptionEnder" />, so their accounts stop syncing and their vault's retention starts from that end.
///     Then it asks Paddle again to cancel the subscriptions the server ended whose cancellation Paddle has yet to confirm
///     (UC-75, FR-BL-12), through <see cref="ISubscriptionCanceller" />. Each subscription is handled in a scope of its own.
/// </summary>
/// <remarks>
///     <para>
///         A past-due subscription is never ended here: it syncs until Paddle ends it (UC-75 AF-05), whose cancellation
///         makes it cancelled, which a later run ends. Running twice, or on two instances, ends nothing twice: an ended
///         subscription is no longer past its end.
///     </para>
///     <para>
///         A failure is logged and tried again on the next run; the others go on. Nothing of a subscription or an account
///         is logged (NFR-10): the run ends with counts.
///     </para>
/// </remarks>
public sealed class SubscriptionEndJob(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<SubscriptionEndJob> logger) : IDailyJob
{
    public string Name => "subscription-end";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await EndPastTheirEndAsync(cancellationToken);
        await CancelPendingAsync(cancellationToken);
    }

    private async Task EndPastTheirEndAsync(CancellationToken cancellationToken)
    {
        List<Guid> due;
        var now = clock.GetUtcNow();

        await using (var scope = scopes.CreateAsyncScope())
        {
            // Few rows: the cancelled subscriptions and the active grants. Which are past their end is the entity's rule.
            var candidates = await scope.ServiceProvider.GetRequiredService<IAsyncReadOnlyRepository<Subscription, long>>()
                .Query()
                .Include(x => x.Account)
                .Where(x => x.Status == SubscriptionStatus.Cancelled
                            || (x.Status == SubscriptionStatus.Active && x.Source == SubscriptionSource.Grant))
                .ToListAsync(cancellationToken);

            due = [.. candidates.Where(x => x.IsPastEnd(now)).Select(x => x.Account.PublicId)];
        }

        var ended = 0;
        var failed = 0;

        foreach (var accountId in due)
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (await EndAsync(accountId))
            {
                case SubscriptionEndOutcome.Ended:
                    ended++;

                    break;
                case SubscriptionEndOutcome.Unavailable:
                    failed++;

                    break;
            }
        }

        logger.Log(failed > 0 ? LogLevel.Warning : LogLevel.Information,
            "Ended subscriptions past their end: {Ended} ended, {Skipped} skipped, {Failed} left for the next run",
            ended, due.Count - ended - failed, failed);
    }

    private async Task<SubscriptionEndOutcome> EndAsync(Guid accountId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();

            return await scope.ServiceProvider.GetRequiredService<ISubscriptionEnder>()
                .EndAsync(accountId, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The type alone: a message may quote what the database was given.
            logger.LogWarning("Could not end a subscription past its end ({Failure})", exception.GetType().Name);

            return SubscriptionEndOutcome.Unavailable;
        }
    }

    private async Task CancelPendingAsync(CancellationToken cancellationToken)
    {
        List<Guid> pending;

        await using (var scope = scopes.CreateAsyncScope())
        {
            pending = await scope.ServiceProvider.GetRequiredService<IAsyncReadOnlyRepository<Subscription, long>>()
                .Query()
                .Where(x => x.PaddleCancelPending)
                .Select(x => x.Account.PublicId)
                .ToListAsync(cancellationToken);
        }

        var cancelled = 0;

        foreach (var accountId in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await CancelAsync(accountId))
            {
                cancelled++;
            }
        }

        logger.Log(cancelled < pending.Count ? LogLevel.Warning : LogLevel.Information,
            "Asked Paddle again to cancel ended subscriptions: {Cancelled} cancelled, {Failed} left for the next run",
            cancelled, pending.Count - cancelled);
    }

    private async Task<bool> CancelAsync(Guid accountId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();

            return await scope.ServiceProvider.GetRequiredService<ISubscriptionCanceller>()
                .CancelAsync(accountId, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The type alone: a message may quote what the database or Paddle was given.
            logger.LogWarning("Could not ask Paddle to cancel an ended subscription ({Failure})", exception.GetType().Name);

            return false;
        }
    }
}
