using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Billing;

/// <summary>What applying one of Paddle's notifications did to the account's subscription (UC-75).</summary>
public enum PaddleEventOutcome
{
    /// <summary>Applied: the subscription matches Paddle's as of the event.</summary>
    Applied,

    /// <summary>Older than the last event applied (AF-03): skipped, but for what cannot regress anything.</summary>
    Older,

    /// <summary>An event of a subscription the server ended: an ended subscription stays ended.</summary>
    Ended,

    /// <summary>A price the server's configuration does not name: nothing changed.</summary>
    UnknownPrice,

    /// <summary>A status Mosaic never sells, such as a trial: nothing changed.</summary>
    UnknownStatus,

    /// <summary>Another Paddle subscription of an account whose subscription is still live: nothing changed.</summary>
    OtherSubscription,

    /// <summary>An adjustment that is not an approved full refund of the first payment within its window: nothing changed.</summary>
    RefundIgnored,

    /// <summary>An adjustment of a subscription the server does not hold: nothing changed.</summary>
    UnknownSubscription
}

/// <summary>The outcome of applying an event, and what the caller saves and announces.</summary>
/// <param name="Outcome">What was done.</param>
/// <param name="Subscription">The account's subscription after the event; <see langword="null" /> while it has none.</param>
/// <param name="IsNew">Whether <paramref name="Subscription" /> was created by the event, to be inserted.</param>
/// <param name="Changed">Whether anything of the subscription changed, to be saved.</param>
/// <param name="Visible">Whether what the devices see changed, to be announced with <c>SubscriptionChanged</c>.</param>
/// <param name="AccountChanged">Whether the account's vault deletion date changed, to be saved with it.</param>
/// <param name="Ended">Whether the event ended the subscription, so Paddle is told to stop billing it.</param>
/// <param name="MissedRenewal">
///     Whether Paddle renewed the subscription at its old price while a change waited for that renewal (UC-73): the change
///     missed it and moves to the next one, which the caller logs.
/// </param>
public sealed record PaddleEventResult(
    PaddleEventOutcome Outcome,
    Subscription? Subscription,
    bool IsNew,
    bool Changed,
    bool Visible,
    bool AccountChanged,
    bool Ended,
    bool MissedRenewal = false);

/// <summary>
///     Applies Paddle's notifications to an account's subscription (UC-75 step 3, FR-BL-04, FR-BL-12): the rules, with
///     nothing read or saved here.
/// </summary>
/// <remarks>
///     <para>
///         <b>Subscription events</b> set the plan and period (from the price, through the configuration), the status, the
///         end of the period paid and Paddle's identifiers. <c>active</c> is <see cref="SubscriptionStatus.Active" />, or
///         <see cref="SubscriptionStatus.Cancelled" /> while a cancellation is scheduled for the period's end (UC-74
///         AF-01); <c>past_due</c> is <see cref="SubscriptionStatus.PastDue" /> (AF-05); <c>canceled</c> and
///         <c>paused</c>, which Mosaic never asks for but Paddle's payment recovery may do, are
///         <see cref="SubscriptionStatus.Cancelled" /> with the period paid ending at the cancellation at the latest, so
///         uploads stop then and UC-76 ends it.
///     </para>
///     <para>
///         <b>A scheduled change (UC-73)</b> is the server's own, as Paddle has no plan change at renewal. Once the server
///         has told Paddle to bill it from the renewal, Paddle replaces the price at once: an event of that price before
///         the renewal is held back, keeping the plan paid for, and the renewal's applies it. The schedule is cleared once
///         the subscription has that plan and period, another price than the one paid for, or stops; when Paddle renews
///         at the old price, the change missed the renewal and moves to the next one.
///     </para>
///     <para>
///         <b>Order (AF-03).</b> An event older than the last one applied is skipped. Only what cannot regress is taken
///         from it: the first payment's transaction and time, which are written once. Payments carry their own order: the
///         payment method follows the latest payment billed. An ended subscription stays ended whatever arrives after.
///     </para>
///     <para>
///         <b>Payments.</b> A completed transaction never changes the status or the plan of a subscription the server
///         holds; it records the first payment and the method of the latest. When it arrives before the subscription's
///         creation, it creates the subscription, active, which the creation then completes.
///     </para>
///     <para>
///         <b>Refunds (FR-BL-12, BR-68).</b> An approved full refund of the first payment, asked for within
///         <see cref="RefundWindow" /> of it, ends the subscription at once. Any other adjustment changes nothing.
///     </para>
///     <para>
///         <b>Another subscription.</b> An account holds one subscription. Events of another Paddle subscription replace it
///         only when it is not live: ended, cancelled past its period, or a grant, which a payment supersedes; never a
///         live grant with a subscription that stopped, cancelled or paused.
///     </para>
/// </remarks>
public static class SubscriptionNotifications
{
    /// <summary>How long after the first payment a refund of it ends the subscription (BR-68).</summary>
    public static readonly TimeSpan RefundWindow = TimeSpan.FromDays(14);

    private const string Pix = "pix";
    private const string CancelAction = "cancel";

    /// <summary>
    ///     Applies <paramref name="paddleEvent" /> to <paramref name="current" />, the subscription of
    ///     <paramref name="account" /> (or none), at <paramref name="now" />.
    /// </summary>
    /// <param name="account">The account the notification names.</param>
    /// <param name="current">Its subscription, or <see langword="null" />.</param>
    /// <param name="paddleEvent">The event.</param>
    /// <param name="prices">Paddle's price identifiers and what each sells.</param>
    /// <param name="vaultRetention">How long the vault is kept once a subscription ends (UC-76).</param>
    /// <param name="now">The server's clock.</param>
    public static PaddleEventResult Apply(Account account, Subscription? current, PaddleEvent paddleEvent,
        IReadOnlyDictionary<string, PlanChoice> prices, TimeSpan vaultRetention, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(paddleEvent);
        ArgumentNullException.ThrowIfNull(prices);

        var before = current is null ? null : State.Of(current);
        var vaultBefore = account.VaultDeletesAt;

        var (outcome, subscription, ended, missed) = paddleEvent switch
        {
            PaddleSubscriptionEvent e => ApplySubscription(account, current, e, prices, now),
            PaddleTransactionEvent e => WithoutSchedule(ApplyTransaction(account, current, e, prices, now)),
            PaddleAdjustmentEvent e => WithoutSchedule(ApplyAdjustment(account, current, e, vaultRetention, now)),
            _ => throw new ArgumentException("An event the server does not apply.", nameof(paddleEvent))
        };

        var after = subscription is null ? null : State.Of(subscription);
        var changed = after is not null && after != before;
        var visible = changed && after!.Visible != before?.Visible;

        if (changed)
        {
            subscription!.UpdatedAt = now;
        }

        return new PaddleEventResult(outcome, subscription, current is null && subscription is not null, changed, visible,
            account.VaultDeletesAt != vaultBefore, ended, missed);
    }

    private static (PaddleEventOutcome, Subscription?, bool, bool) WithoutSchedule(
        (PaddleEventOutcome Outcome, Subscription? Subscription, bool Ended) result) =>
        (result.Outcome, result.Subscription, result.Ended, false);

    private static (PaddleEventOutcome, Subscription?, bool, bool) ApplySubscription(Account account, Subscription? current,
        PaddleSubscriptionEvent e, IReadOnlyDictionary<string, PlanChoice> prices, DateTimeOffset now)
    {
        if (current is not null && Holds(current, e.SubscriptionId) && current.Status == SubscriptionStatus.Ended)
        {
            return (PaddleEventOutcome.Ended, current, false, false);
        }

        if (current is not null && !Holds(current, e.SubscriptionId) && IsLivePaid(current, now))
        {
            return (PaddleEventOutcome.OtherSubscription, current, false, false);
        }

        if (e.PriceId is null || !prices.TryGetValue(e.PriceId, out var choice))
        {
            return (PaddleEventOutcome.UnknownPrice, current, false, false);
        }

        if (StatusOf(e) is not { } mapped)
        {
            return (PaddleEventOutcome.UnknownStatus, current, false, false);
        }

        var (status, stoppedAt) = mapped;

        // A paid subscription that stopped never takes a live grant's place: it is the one the grant replaced (UC-77),
        // whose cancellation Paddle tells of afterwards.
        if (stoppedAt is not null && current is { Source: SubscriptionSource.Grant } && current.AcceptsUploads(now))
        {
            return (PaddleEventOutcome.OtherSubscription, current, false, false);
        }

        var subscription = Held(account, current, e.SubscriptionId);

        MergeFirstPayment(subscription, e.TransactionId, e.FirstBilledAt);

        if (subscription.LastEventAt is { } last && e.OccurredAt < last)
        {
            return (PaddleEventOutcome.Older, subscription, false, false);
        }

        var before = new PlanChoice(subscription.Plan, subscription.Period ?? choice.Period);
        var heldBack = IsHeldBack(subscription, choice, e);

        subscription.PaddleCustomerId = e.CustomerId ?? subscription.PaddleCustomerId;
        subscription.Status = status;
        subscription.LastEventAt = e.OccurredAt;

        if (!heldBack)
        {
            subscription.Plan = choice.Plan;
            subscription.Period = choice.Period;
        }

        var missed = false;

        if (stoppedAt is { } at)
        {
            subscription.CurrentPeriodEndsAt = subscription.CurrentPeriodEndsAt is { } paid && paid < at ? paid : at;
            subscription.ClearSchedule();
        }
        else
        {
            subscription.CurrentPeriodEndsAt = e.PeriodEndsAt ?? subscription.CurrentPeriodEndsAt;
            missed = Reschedule(subscription, choice, before, heldBack, e);
        }

        if (status == SubscriptionStatus.Active)
        {
            account.VaultDeletesAt = null;
        }

        return (PaddleEventOutcome.Applied, subscription, false, missed);
    }

    /// <summary>
    ///     Whether <paramref name="e" /> is Paddle's own account of the scheduled change the server told it of, before the
    ///     renewal it waits for (UC-73 step 3): Paddle replaces the price at once, billing it from the renewal, so the plan
    ///     paid for stays until then. Times are compared as PostgreSQL keeps them, to the microsecond.
    /// </summary>
    private static bool IsHeldBack(Subscription subscription, PlanChoice choice, PaddleSubscriptionEvent e) =>
        subscription.ScheduledSentAt is not null
        && subscription.ScheduledAt is { } renewal
        && choice == subscription.ScheduledChoice
        && Microseconds(e.OccurredAt) < Microseconds(renewal)
        && (e.PeriodEndsAt is not { } ends || Microseconds(ends) <= Microseconds(renewal));

    /// <summary>
    ///     What an event leaves of a scheduled change: cleared once the subscription has its plan and period, or another
    ///     price than the one paid for; moved to the next renewal when Paddle renewed at the old price, the change having
    ///     missed it (answered <see langword="true" />); kept otherwise.
    /// </summary>
    private static bool Reschedule(Subscription subscription, PlanChoice choice, PlanChoice before, bool heldBack,
        PaddleSubscriptionEvent e)
    {
        if (subscription.ScheduledChoice is not { } scheduled || heldBack)
        {
            return false;
        }

        if (choice == scheduled || choice != before)
        {
            subscription.ClearSchedule();

            return false;
        }

        if (subscription.ScheduledAt is not { } renewal || e.PeriodEndsAt is not { } ends
                                                        || Microseconds(ends) <= Microseconds(renewal))
        {
            return false;
        }

        subscription.ScheduledAt = ends;
        subscription.ScheduledSentAt = null;

        return true;
    }

    private static (PaddleEventOutcome, Subscription?, bool) ApplyTransaction(Account account, Subscription? current,
        PaddleTransactionEvent e, IReadOnlyDictionary<string, PlanChoice> prices, DateTimeOffset now)
    {
        if (current is not null && Holds(current, e.SubscriptionId))
        {
            if (current.Status == SubscriptionStatus.Ended)
            {
                return (PaddleEventOutcome.Ended, current, false);
            }
        }
        else
        {
            if (current is not null && IsLivePaid(current, now))
            {
                return (PaddleEventOutcome.OtherSubscription, current, false);
            }

            if (e.PriceId is null || !prices.TryGetValue(e.PriceId, out var choice))
            {
                return (PaddleEventOutcome.UnknownPrice, current, false);
            }

            // Paid before Paddle told of the subscription: it exists, and is active; its creation completes it.
            current = Held(account, current, e.SubscriptionId);
            current.PaddleCustomerId = e.CustomerId;
            current.Plan = choice.Plan;
            current.Period = choice.Period;
            current.Status = SubscriptionStatus.Active;
            current.CurrentPeriodEndsAt = e.PeriodEndsAt;
            account.VaultDeletesAt = null;
        }

        if (e.IsCheckout && current.FirstTransactionId is null)
        {
            current.FirstTransactionId = e.TransactionId;
        }

        if (e.TransactionId == current.FirstTransactionId)
        {
            current.FirstPaidAt ??= e.BilledAt;
        }

        if (e.PaymentMethod is { } method && (current.LastPaymentAt is null || e.BilledAt >= current.LastPaymentAt))
        {
            current.PaysWithPix = method == Pix;
            current.LastPaymentAt = e.BilledAt;
        }

        return (PaddleEventOutcome.Applied, current, false);
    }

    private static (PaddleEventOutcome, Subscription?, bool) ApplyAdjustment(Account account, Subscription? current,
        PaddleAdjustmentEvent e, TimeSpan vaultRetention, DateTimeOffset now)
    {
        if (current is null || !Holds(current, e.SubscriptionId))
        {
            return (PaddleEventOutcome.UnknownSubscription, current, false);
        }

        if (current.Status == SubscriptionStatus.Ended)
        {
            return (PaddleEventOutcome.Ended, current, false);
        }

        if (!e.IsApprovedFullRefund || e.TransactionId != current.FirstTransactionId
                                    || current.FirstPaidAt is not { } paidAt || e.CreatedAt - paidAt > RefundWindow)
        {
            return (PaddleEventOutcome.RefundIgnored, current, false);
        }

        // A refund ends the subscription whenever it arrives: nothing older can undo it, since an ended one stays ended.
        current.End(account, now, vaultRetention);

        if (current.LastEventAt is null || e.OccurredAt > current.LastEventAt)
        {
            current.LastEventAt = e.OccurredAt;
        }

        return (PaddleEventOutcome.Applied, current, true);
    }

    /// <summary>
    ///     The status an event gives, and when a stopped subscription stopped; <see langword="null" /> for a status Mosaic
    ///     never sells.
    /// </summary>
    private static (SubscriptionStatus Status, DateTimeOffset? StoppedAt)? StatusOf(PaddleSubscriptionEvent e) =>
        e.Status switch
        {
            PaddleStatuses.Active when e.ScheduledAction == CancelAction => (SubscriptionStatus.Cancelled, null),
            PaddleStatuses.Active => (SubscriptionStatus.Active, null),
            PaddleStatuses.PastDue => (SubscriptionStatus.PastDue, null),
            PaddleStatuses.Canceled => (SubscriptionStatus.Cancelled, e.CanceledAt ?? e.OccurredAt),
            PaddleStatuses.Paused => (SubscriptionStatus.Cancelled, e.PausedAt ?? e.OccurredAt),
            _ => null
        };

    private static bool Holds(Subscription subscription, string paddleSubscriptionId) =>
        subscription.Source == SubscriptionSource.Paddle && subscription.PaddleSubscriptionId == paddleSubscriptionId;

    private static bool IsLivePaid(Subscription subscription, DateTimeOffset now) =>
        subscription.Source == SubscriptionSource.Paddle && subscription.AcceptsUploads(now);

    /// <summary>
    ///     The account's subscription for the Paddle subscription <paramref name="paddleSubscriptionId" />: the one held, a
    ///     new one, or the row of one that is no longer live, started afresh for it.
    /// </summary>
    private static Subscription Held(Account account, Subscription? current, string paddleSubscriptionId)
    {
        if (current is not null && Holds(current, paddleSubscriptionId))
        {
            return current;
        }

        var subscription = current ?? new Subscription { AccountId = account.Id };

        subscription.Source = SubscriptionSource.Paddle;
        subscription.PaddleSubscriptionId = paddleSubscriptionId;
        subscription.PaddleCustomerId = null;
        subscription.CurrentPeriodEndsAt = null;
        subscription.PaysWithPix = false;
        subscription.FirstPaidAt = null;
        subscription.FirstTransactionId = null;
        subscription.LastEventAt = null;
        subscription.LastPaymentAt = null;
        subscription.PaddleCancelPending = false;
        subscription.ClearSchedule();

        return subscription;
    }

    private static void MergeFirstPayment(Subscription subscription, string? transactionId, DateTimeOffset? paidAt)
    {
        subscription.FirstTransactionId ??= transactionId;
        subscription.FirstPaidAt ??= paidAt;
    }

    /// <summary>Everything kept of a subscription but its update time, to tell whether an event changed it.</summary>
    private sealed record State(
        VisibleState Visible,
        string? PaddleSubscriptionId,
        string? PaddleCustomerId,
        DateTimeOffset? FirstPaidAt,
        string? FirstTransactionId,
        DateTimeOffset? LastEventAt,
        DateTimeOffset? LastPaymentAt,
        bool PaddleCancelPending,
        DateTimeOffset? ScheduledSentAt)
    {
        public static State Of(Subscription s) => new(
            new VisibleState(s.Source, s.Plan, s.Period, s.Status, Microseconds(s.CurrentPeriodEndsAt), s.ScheduledPlan,
                s.ScheduledPeriod, Microseconds(s.ScheduledAt), s.PaysWithPix),
            s.PaddleSubscriptionId, s.PaddleCustomerId, Microseconds(s.FirstPaidAt), s.FirstTransactionId,
            Microseconds(s.LastEventAt), Microseconds(s.LastPaymentAt), s.PaddleCancelPending,
            Microseconds(s.ScheduledSentAt));
    }

    /// <summary>
    ///     A time as PostgreSQL keeps it, to the microsecond: a subscription read back from the database is then equal to
    ///     the one an event leaves with the same times in finer ticks, and nothing is announced twice; and a time read back
    ///     compares with an event's as it would have before it was saved.
    /// </summary>
    private static DateTimeOffset? Microseconds(DateTimeOffset? time) => time is { } value ? Microseconds(value) : null;

    private static DateTimeOffset Microseconds(DateTimeOffset time) =>
        time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMicrosecond));

    /// <summary>What <c>SubscriptionChanged</c> tells the devices.</summary>
    private sealed record VisibleState(
        SubscriptionSource Source,
        Plan Plan,
        BillingPeriod? Period,
        SubscriptionStatus Status,
        DateTimeOffset? CurrentPeriodEndsAt,
        Plan? ScheduledPlan,
        BillingPeriod? ScheduledPeriod,
        DateTimeOffset? ScheduledAt,
        bool PaysWithPix);
}
