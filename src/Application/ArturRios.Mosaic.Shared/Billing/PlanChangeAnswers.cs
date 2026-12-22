using ArturRios.Billing;
using ArturRios.Mosaic.Shared.Messages;

namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>How a change of plan answers the payment provider's refusals of it (UC-73): what the app is told, and its code.</summary>
public static class PlanChangeAnswers
{
    /// <summary>
    ///     The refusal the provider's <paramref name="outcome" /> is told as: the provider refused the change (a declined
    ///     card, a change already waiting), or could not be reached. Nothing changed either way.
    /// </summary>
    public static PlanChangeRefusal RefusalOf(BillingOutcomes outcome) => outcome == BillingOutcomes.Rejected
        ? new PlanChangeRefusal(SubscriptionMessages.ChangeRefused, "change-refused")
        : Unavailable;

    /// <summary>The refusal of a change the provider could not be reached for.</summary>
    public static PlanChangeRefusal Unavailable { get; } =
        new(SubscriptionMessages.BillingUnavailable, "billing-unavailable");
}
