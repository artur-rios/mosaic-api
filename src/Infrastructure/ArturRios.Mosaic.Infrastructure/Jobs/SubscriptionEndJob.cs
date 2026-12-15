using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Jobs;

/// <summary>
///     Ends the subscriptions whose paid period is over without a renewal, so their accounts stop syncing and their vault's
///     retention period starts: UC-76 (End a subscription) gives it that part. Today it asks Paddle again to cancel the
///     subscriptions the server ended whose cancellation Paddle has yet to confirm (UC-75, FR-BL-12), through
///     <see cref="ISubscriptionCanceller" />, each in a scope of its own.
/// </summary>
/// <remarks>
///     A cancellation that fails is logged and tried again on the next run; the others go on. Nothing of a subscription
///     or an account is logged (NFR-10): the run ends with one line of counts.
/// </remarks>
public sealed class SubscriptionEndJob(IServiceScopeFactory scopes, ILogger<SubscriptionEndJob> logger) : IDailyJob
{
    public string Name => "subscription-end";

    public async Task RunAsync(CancellationToken cancellationToken)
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
