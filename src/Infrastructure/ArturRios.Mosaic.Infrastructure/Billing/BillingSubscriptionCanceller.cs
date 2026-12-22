using ArturRios.Billing;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Billing;

/// <summary>
///     <see cref="ISubscriptionCanceller" /> with payments on: asks the payment provider to cancel the account's paid
///     subscription at once, as an account's closure needs (UC-08). One the server holds ended, or a grant, has nothing to
///     cancel.
/// </summary>
/// <remarks>
///     The request carries an idempotency key of the account's, so a closure tried again is the same cancellation at the
///     provider. A refusal is checked against the provider's state of the subscription: one it already cancelled counts
///     as cancelled. Nothing of the subscription is logged (NFR-10).
/// </remarks>
public sealed class BillingSubscriptionCanceller(
    IAsyncReadOnlyRepository<Subscription, long> subscriptions,
    IBillingProvider provider,
    ILogger<BillingSubscriptionCanceller> logger) : ISubscriptionCanceller
{
    public async Task<bool> CancelAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var subscription = await subscriptions.Query()
            .FirstOrDefaultAsync(x => x.Account.PublicId == accountId, cancellationToken);

        if (subscription is not { Source: SubscriptionSource.Paid, ProviderSubscriptionId: { } subscriptionId }
            || subscription.Status == SubscriptionStatus.Ended)
        {
            return true;
        }

        var cancelled = await provider.CancelSubscriptionAsync(subscriptionId,
            SubscriptionCancellationTimings.Immediately, $"close:{accountId:D}", cancellationToken);

        switch (cancelled.Outcome)
        {
            case BillingOutcomes.Ok:
                logger.LogInformation("The provider cancelled a subscription");

                return true;
            case BillingOutcomes.Rejected:
                // Refused, as for a subscription the provider ended already: its state says whether it is.
                var state = await provider.GetSubscriptionStateAsync(subscriptionId, cancellationToken);

                if (state is { Outcome: BillingOutcomes.Ok, Value: SubscriptionCancellationStates.Canceled })
                {
                    logger.LogInformation("The provider had cancelled the subscription already");

                    return true;
                }

                logger.LogWarning("The provider refused to cancel a subscription");

                return false;
            default:
                logger.LogWarning("The provider could not be reached to cancel a subscription");

                return false;
        }
    }
}
