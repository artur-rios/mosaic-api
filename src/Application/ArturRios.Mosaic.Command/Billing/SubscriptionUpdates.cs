using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Command.Billing;

/// <summary>
///     Saves a change of the server's own to a subscription the provider's events may be changing at the same time:
///     read again and changed anew when an event was saved first.
/// </summary>
public static class SubscriptionUpdates
{
    /// <summary>How many times the change is saved while events of the subscription keep being saved first.</summary>
    public const int SaveAttempts = 3;

    /// <summary>
    ///     Applies <paramref name="change" /> to <paramref name="subscription" /> and saves it, reading it again after a
    ///     concurrency conflict, up to <see cref="SaveAttempts" /> times. <paramref name="change" /> answers whether the
    ///     change still applies to the subscription as read; when it no longer does, nothing is saved. Answers the
    ///     subscription saved, or <see langword="null" /> when it was not.
    /// </summary>
    public static async Task<Subscription?> SaveAsync(IAsyncRepository<Subscription, long> subscriptions,
        Subscription subscription, Func<Subscription, bool> change, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(clock);

        var current = subscription;

        for (var attempt = 1; attempt <= SaveAttempts; attempt++)
        {
            if (!change(current))
            {
                return null;
            }

            current.UpdatedAt = clock.GetUtcNow();

            // Not the request's token: a change the provider has made is saved or not, never half.
            var saved = await subscriptions.UpdateAsync(current, CancellationToken.None);

            if (saved.Success)
            {
                return current;
            }

            if (!saved.Errors.Contains(RelationalErrors.ConcurrencyMessage))
            {
                return null;
            }

            // Read afresh: a failed save leaves nothing of what it changed in the context.
            var id = current.Id;
            var read = await subscriptions.Query().FirstOrDefaultAsync(x => x.Id == id, CancellationToken.None);

            if (read is null)
            {
                return null;
            }

            current = read;
        }

        return null;
    }
}
