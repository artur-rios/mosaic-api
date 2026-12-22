using ArturRios.Billing;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Shared.Billing;

namespace ArturRios.Mosaic.Command.Billing;

/// <summary>What the server takes from one of the payment provider's events (UC-75 step 3).</summary>
public static class ProviderEvents
{
    /// <summary>
    ///     The subscription event <paramref name="billingEvent" /> carries, in the domain's terms; <see langword="null" />
    ///     for an event of no subscription, such as a one-off purchase or a checkout.
    /// </summary>
    public static ProviderSubscriptionEvent? SubscriptionEventOf(BillingProviderEvent billingEvent)
    {
        ArgumentNullException.ThrowIfNull(billingEvent);

        return billingEvent.Subscription is not { } subscription
            ? null
            : new ProviderSubscriptionEvent(
                billingEvent.OccurredAt,
                subscription.Id,
                subscription.CustomerId,
                StateOf(subscription.State),
                BillingPlans.ChoiceOf(subscription.PlanCode, subscription.Cycle),
                subscription.PeriodEndsAt,
                subscription.CancelsAtPeriodEnd);
    }

    /// <summary>
    ///     The account a subscription's checkout was started for: the public identifier the server gave the checkout as its
    ///     reference, which the provider hands back only when its proof verifies. <see langword="null" /> otherwise, as for
    ///     another app's subscription of the same seller.
    /// </summary>
    public static Guid? AccountOf(ProviderSubscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        return Guid.TryParseExact(subscription.Reference, "D", out var accountId) ? accountId : null;
    }

    /// <summary>
    ///     The provider's states as Mosaic tells them apart: a trial counts as active, and anything Mosaic never sells
    ///     (incomplete, paused) as other.
    /// </summary>
    public static ProviderSubscriptionState StateOf(SubscriptionStates state) => state switch
    {
        SubscriptionStates.Active or SubscriptionStates.Trialing => ProviderSubscriptionState.Active,
        SubscriptionStates.PastDue => ProviderSubscriptionState.PastDue,
        SubscriptionStates.Unpaid => ProviderSubscriptionState.Unpaid,
        SubscriptionStates.Canceled => ProviderSubscriptionState.Canceled,
        _ => ProviderSubscriptionState.Other
    };
}
