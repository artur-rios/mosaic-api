namespace ArturRios.Mosaic.Shared.Payments;

/// <summary>How Paddle bills a change of a subscription's price (<c>proration_billing_mode</c>, UC-73).</summary>
public enum PaddleBilling
{
    /// <summary>
    ///     <c>prorated_immediately</c>: the difference for the rest of the period is charged now, and the change is kept
    ///     only if it is paid (<c>on_payment_failure</c> <c>prevent_change</c>). An upgrade (step 2).
    /// </summary>
    ProratedImmediately,

    /// <summary>
    ///     <c>do_not_bill</c>: nothing is charged or credited now, and the new price is billed from the renewal. A change
    ///     scheduled for the renewal (step 3, AF-01), told to Paddle shortly before it, or undone (AF-04).
    /// </summary>
    DoNotBill
}

/// <summary>
///     A change of a Paddle subscription's price (<c>PATCH /subscriptions/{id}</c>, UC-73): the one item becomes
///     <paramref name="PriceId" />.
/// </summary>
/// <param name="SubscriptionId">Paddle's identifier of the subscription (<c>sub_…</c>).</param>
/// <param name="PriceId">The price that replaces the subscription's.</param>
/// <param name="Billing">How the change is billed.</param>
/// <param name="NextBilledAt">
///     The renewal to keep, for a change of period billed from the renewal: Paddle would otherwise start the new period
///     from the current one's start. <see langword="null" /> leaves Paddle's.
/// </param>
public sealed record PaddleItemsChange(
    string SubscriptionId,
    string PriceId,
    PaddleBilling Billing,
    DateTimeOffset? NextBilledAt = null);

/// <summary>What Paddle answered to a change of a subscription, or to its preview.</summary>
public enum PaddleUpdateOutcome
{
    /// <summary>Paddle made the change, or previewed it.</summary>
    Updated,

    /// <summary>The charge the change needed was declined (<c>subscription_payment_declined</c>): nothing changed.</summary>
    PaymentDeclined,

    /// <summary>The subscription is past due (<c>subscription_update_when_past_due</c>): Paddle changes nothing then.</summary>
    PastDue,

    /// <summary>
    ///     A cancellation or pause is scheduled, or the subscription is cancelled (<c>subscription_locked_pending_changes</c>,
    ///     <c>subscription_update_when_canceled</c>): nothing changed.
    /// </summary>
    Cancelled,

    /// <summary>
    ///     Paddle is renewing the subscription, within 30 minutes of it (<c>subscription_locked_renewal</c>,
    ///     <c>subscription_locked_processing</c>): nothing changed, and it may be asked again after the renewal.
    /// </summary>
    RenewalLocked,

    /// <summary>Paddle refused the request for another reason of its own: nothing changed.</summary>
    Refused,

    /// <summary>Paddle could not be reached, refused the key or the rate, or failed: whether it changed is not known.</summary>
    Unavailable
}

/// <summary>Paddle's answer to a change of a subscription.</summary>
/// <param name="Outcome">What Paddle answered.</param>
/// <param name="UpdatedAt">The subscription's <c>updated_at</c> after the change, when Paddle made it.</param>
public sealed record PaddleUpdate(PaddleUpdateOutcome Outcome, DateTimeOffset? UpdatedAt = null)
{
    /// <summary>Whether Paddle answered that it did not make the change: a definite refusal, not a lost answer.</summary>
    public bool Refused => Outcome is not (PaddleUpdateOutcome.Updated or PaddleUpdateOutcome.Unavailable);
}

/// <summary>An amount Paddle charges, in the lowest denomination of its currency (cents, centavos).</summary>
/// <param name="Minor">The amount, in the currency's lowest denomination.</param>
/// <param name="Currency">The ISO 4217 code, such as <c>USD</c> or <c>BRL</c>.</param>
public sealed record PaddleAmount(long Minor, string Currency);

/// <summary>
///     Paddle's preview of a change of a subscription (<c>PATCH /subscriptions/{id}/preview</c>, UC-73 step 1): what it
///     charges now, and what it bills from the renewal, tax included, in the subscription's currency.
/// </summary>
/// <param name="Outcome">What Paddle answered; the amounts are set when <see cref="PaddleUpdateOutcome.Updated" />.</param>
/// <param name="ChargeNow">What is charged now; <see langword="null" /> when nothing is.</param>
/// <param name="Renewal">What each renewal bills from then.</param>
/// <param name="RenewsAt">When the next renewal is.</param>
public sealed record PaddleUpdatePreview(
    PaddleUpdateOutcome Outcome,
    PaddleAmount? ChargeNow = null,
    PaddleAmount? Renewal = null,
    DateTimeOffset? RenewsAt = null);
