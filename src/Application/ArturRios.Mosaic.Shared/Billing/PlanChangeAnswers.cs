using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Payments;

namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>How a change of plan answers Paddle's refusals of it (UC-73): what the app is told, and its code.</summary>
public static class PlanChangeAnswers
{
    /// <summary>The refusal Paddle's <paramref name="outcome" /> is told as.</summary>
    public static PlanChangeRefusal RefusalOf(PaddleUpdateOutcome outcome) => outcome switch
    {
        PaddleUpdateOutcome.PaymentDeclined => new PlanChangeRefusal(SubscriptionMessages.PaymentDeclined,
            "payment-declined"),
        PaddleUpdateOutcome.PastDue => new PlanChangeRefusal(SubscriptionMessages.SubscriptionPastDue,
            "subscription-past-due"),
        PaddleUpdateOutcome.Cancelled => new PlanChangeRefusal(SubscriptionMessages.SubscriptionCancelled,
            "subscription-cancelled"),
        PaddleUpdateOutcome.RenewalLocked => new PlanChangeRefusal(SubscriptionMessages.RenewalInProgress,
            "renewal-in-progress"),
        _ => new PlanChangeRefusal(SubscriptionMessages.CheckoutUnavailable, "paddle-unavailable")
    };

    /// <summary>The refusal a change that could not be saved is told as.</summary>
    public static PlanChangeRefusal NotSaved { get; } =
        new(SubscriptionMessages.PlanChangeUnavailable, "plan-change-unavailable");
}
