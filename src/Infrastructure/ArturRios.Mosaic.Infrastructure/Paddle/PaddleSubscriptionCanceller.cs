using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Paddle;

/// <summary>
///     <see cref="ISubscriptionCanceller" /> with payments on: asks Paddle, through <see cref="IPaddleClient" />, to cancel
///     the account's Paddle subscription at once, when Paddle may still bill it. A subscription that is live (active,
///     past due, or cancelled for the period's end) is cancelled now, as an account's closure needs (UC-08); one the server
///     ended is cancelled while Paddle has yet to confirm it (UC-75, FR-BL-12), and its pending mark is cleared once Paddle
///     has. A grant, or a subscription Paddle cancelled already, has nothing to cancel.
/// </summary>
/// <remarks>
///     Asking again is harmless: Paddle's answer for a subscription cancelled already counts as cancelled. Nothing of the
///     subscription is logged (NFR-10).
/// </remarks>
public sealed class PaddleSubscriptionCanceller(
    IAsyncRepository<Subscription, long> subscriptions,
    IPaddleClient paddle,
    ILogger<PaddleSubscriptionCanceller> logger) : ISubscriptionCanceller
{
    public async Task<bool> CancelAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var subscription = await subscriptions.Query()
            .FirstOrDefaultAsync(x => x.Account.PublicId == accountId, cancellationToken);

        if (subscription is not { Source: SubscriptionSource.Paddle, PaddleSubscriptionId: { } paddleSubscriptionId }
            || (subscription.Status == SubscriptionStatus.Ended && !subscription.PaddleCancelPending))
        {
            return true;
        }

        bool cancelled;

        try
        {
            cancelled = await paddle.CancelSubscriptionAsync(paddleSubscriptionId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not ask Paddle to cancel a subscription ({Failure})", exception.GetType().Name);

            return false;
        }

        if (!cancelled)
        {
            return false;
        }

        if (subscription.PaddleCancelPending)
        {
            subscription.PaddleCancelPending = false;
            var saved = await subscriptions.UpdateAsync(subscription, cancellationToken);

            // Paddle cancelled it: a mark left behind only makes the daily job ask again, which changes nothing.
            if (!saved.Success)
            {
                logger.LogWarning("Paddle cancelled an ended subscription, but its pending mark could not be cleared");
            }
        }

        logger.LogInformation("Paddle cancelled a subscription");

        return true;
    }
}
