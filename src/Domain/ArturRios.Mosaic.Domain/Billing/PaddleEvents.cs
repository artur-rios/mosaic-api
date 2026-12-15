using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Billing;

/// <summary>A plan and its period, as one of Paddle's prices sells it (<c>MOSAIC_PADDLE_PRICE_&lt;PLAN&gt;_&lt;PERIOD&gt;</c>).</summary>
public sealed record PlanChoice(Plan Plan, BillingPeriod Period);

/// <summary>Paddle's subscription statuses (<c>data.status</c> of a subscription event).</summary>
public static class PaddleStatuses
{
    public const string Active = "active";
    public const string PastDue = "past_due";
    public const string Canceled = "canceled";
    public const string Paused = "paused";
}

/// <summary>
///     What the server takes from one of Paddle's notifications to apply it (UC-75 step 3): only the fields it uses,
///     never the body. <see cref="OccurredAt" /> is when the event occurred at Paddle, the order they are applied in
///     (AF-03).
/// </summary>
public abstract record PaddleEvent(DateTimeOffset OccurredAt);

/// <summary>
///     A <c>subscription.created</c>, <c>.activated</c>, <c>.updated</c>, <c>.past_due</c>, <c>.canceled</c> or other
///     subscription event: the subscription entity as Paddle holds it after the event.
/// </summary>
/// <param name="OccurredAt">The envelope's <c>occurred_at</c>.</param>
/// <param name="SubscriptionId"><c>data.id</c>.</param>
/// <param name="CustomerId"><c>data.customer_id</c>.</param>
/// <param name="Status"><c>data.status</c>, one of <see cref="PaddleStatuses" /> or another Mosaic never sells.</param>
/// <param name="PriceId">The price of the subscription's active item, <c>data.items[].price.id</c>.</param>
/// <param name="PeriodEndsAt"><c>data.current_billing_period.ends_at</c>; none once canceled or paused.</param>
/// <param name="ScheduledAction"><c>data.scheduled_change.action</c>: <c>cancel</c>, <c>pause</c> or <c>resume</c>.</param>
/// <param name="CanceledAt"><c>data.canceled_at</c>.</param>
/// <param name="PausedAt"><c>data.paused_at</c>.</param>
/// <param name="FirstBilledAt"><c>data.first_billed_at</c>: when the first payment was made.</param>
/// <param name="TransactionId"><c>data.transaction_id</c>, on <c>subscription.created</c> only: the first payment's.</param>
public sealed record PaddleSubscriptionEvent(
    DateTimeOffset OccurredAt,
    string SubscriptionId,
    string? CustomerId,
    string Status,
    string? PriceId,
    DateTimeOffset? PeriodEndsAt,
    string? ScheduledAction,
    DateTimeOffset? CanceledAt,
    DateTimeOffset? PausedAt,
    DateTimeOffset? FirstBilledAt,
    string? TransactionId) : PaddleEvent(OccurredAt);

/// <summary>A <c>transaction.completed</c> of a subscription: a payment made.</summary>
/// <param name="OccurredAt">The envelope's <c>occurred_at</c>.</param>
/// <param name="TransactionId"><c>data.id</c>.</param>
/// <param name="SubscriptionId"><c>data.subscription_id</c>.</param>
/// <param name="CustomerId"><c>data.customer_id</c>.</param>
/// <param name="Origin">
///     <c>data.origin</c>: <c>web</c> or <c>api</c> for the checkout's, <c>subscription_*</c> for those the subscription
///     made later.
/// </param>
/// <param name="BilledAt"><c>data.billed_at</c>.</param>
/// <param name="PriceId"><c>data.items[].price.id</c>.</param>
/// <param name="PeriodEndsAt"><c>data.billing_period.ends_at</c>.</param>
/// <param name="PaymentMethod">The captured payment's <c>method_details.type</c>, such as <c>card</c> or <c>pix</c>.</param>
public sealed record PaddleTransactionEvent(
    DateTimeOffset OccurredAt,
    string TransactionId,
    string SubscriptionId,
    string? CustomerId,
    string? Origin,
    DateTimeOffset BilledAt,
    string? PriceId,
    DateTimeOffset? PeriodEndsAt,
    string? PaymentMethod) : PaddleEvent(OccurredAt)
{
    /// <summary>Whether it is the checkout's own transaction, not one the subscription made later.</summary>
    public bool IsCheckout => Origin is "web" or "api";
}

/// <summary>An <c>adjustment.created</c> or <c>.updated</c>: a refund, a credit or a chargeback.</summary>
/// <param name="OccurredAt">The envelope's <c>occurred_at</c>.</param>
/// <param name="Action"><c>data.action</c>: <c>refund</c>, <c>credit</c>, <c>chargeback</c>…</param>
/// <param name="Type"><c>data.type</c>: <c>full</c> or <c>partial</c>.</param>
/// <param name="Status"><c>data.status</c>: <c>pending_approval</c>, <c>approved</c>, <c>rejected</c> or <c>reversed</c>.</param>
/// <param name="TransactionId"><c>data.transaction_id</c>: the payment adjusted.</param>
/// <param name="SubscriptionId"><c>data.subscription_id</c>.</param>
/// <param name="CreatedAt"><c>data.created_at</c>: when the refund was asked for.</param>
public sealed record PaddleAdjustmentEvent(
    DateTimeOffset OccurredAt,
    string Action,
    string? Type,
    string Status,
    string TransactionId,
    string SubscriptionId,
    DateTimeOffset CreatedAt) : PaddleEvent(OccurredAt)
{
    /// <summary>Whether it gives back the whole of a payment, approved.</summary>
    public bool IsApprovedFullRefund => Action == "refund" && Type == "full" && Status == "approved";
}
