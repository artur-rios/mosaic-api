using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Jobs;
using ArturRios.Mosaic.Shared.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Jobs;

/// <summary>
///     Tells Paddle of the changes of plan scheduled for a renewal within <see cref="PlanChanges.PaddleNotice" />, and not
///     yet told (UC-73 step 3, AF-01): Paddle has no plan change at renewal, so it is asked to bill the new price from then
///     (<see cref="IScheduledChangeNotice" />), each subscription in a scope of its own.
/// </summary>
/// <remarks>
///     Only an active paid subscription is told: Paddle changes nothing of one past due, and a cancelled one ends at the
///     renewal. A change Paddle refuses is tried again on the next run, the renewal being three runs away; one whose answer
///     never came counts as told, since Paddle may have taken it, and if it missed the renewal it moves to the next
///     (UC-75). Nothing of a subscription is logged (NFR-10): the run ends with one line of counts.
/// </remarks>
public sealed class ScheduledChangeJob(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ScheduledChangeJob> logger)
    : IDailyJob
{
    public string Name => "scheduled-change";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var horizon = now + PlanChanges.PaddleNotice;
        List<long> due;

        await using (var scope = scopes.CreateAsyncScope())
        {
            due = await scope.ServiceProvider.GetRequiredService<IAsyncReadOnlyRepository<Subscription, long>>()
                .Query()
                .Where(x => x.Source == SubscriptionSource.Paddle && x.Status == SubscriptionStatus.Active
                                                                  && x.ScheduledPlan != null && x.ScheduledSentAt == null
                                                                  && x.ScheduledAt > now && x.ScheduledAt <= horizon)
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);
        }

        var sent = 0;

        foreach (var id in due)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await SendAsync(id, now))
            {
                sent++;
            }
        }

        logger.Log(sent < due.Count ? LogLevel.Warning : LogLevel.Information,
            "Told Paddle of scheduled changes of plan: {Sent} told, {Failed} left for the next run", sent, due.Count - sent);
    }

    private async Task<bool> SendAsync(long id, DateTimeOffset now)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var subscription = await scope.ServiceProvider.GetRequiredService<IAsyncRepository<Subscription, long>>()
                .Query()
                .FirstOrDefaultAsync(x => x.Id == id, CancellationToken.None);

            // Changed since it was listed: kept, applied, or told by its own request.
            if (subscription is not { Status: SubscriptionStatus.Active, ScheduledPlan: not null, ScheduledSentAt: null }
                || subscription.ScheduledAt <= now)
            {
                return true;
            }

            var update = await scope.ServiceProvider.GetRequiredService<IScheduledChangeNotice>()
                .SendAsync(subscription, CancellationToken.None);

            return update?.Outcome == PaddleUpdateOutcome.Updated;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The type alone: a message may quote what the database or Paddle was given.
            logger.LogWarning("Could not tell Paddle of a scheduled change ({Failure})", exception.GetType().Name);

            return false;
        }
    }
}
