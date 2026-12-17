using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Billing;

/// <summary>What applying one of the provider's subscription events did to the account's subscription (UC-75).</summary>
public enum SubscriptionEventOutcome
{
    /// <summary>Applied: the subscription matches the provider's as of the event.</summary>
    Applied,

    /// <summary>Older than the last event applied (AF-03): skipped.</summary>
    Older,

    /// <summary>An event of a subscription that ended, or of one ending that the server never held: nothing changed.</summary>
    Ended,

    /// <summary>A price the server's configuration does not name: nothing changed.</summary>
    UnknownPrice,

    /// <summary>A state Mosaic never sells, such as paused: nothing changed.</summary>
    UnknownStatus,

    /// <summary>Another paid subscription of an account whose subscription is still live: nothing changed.</summary>
    OtherSubscription
}

/// <summary>The outcome of applying an event, and what the caller saves and announces.</summary>
/// <param name="Outcome">What was done.</param>
/// <param name="Subscription">The account's subscription after the event; <see langword="null" /> while it has none.</param>
/// <param name="IsNew">Whether <paramref name="Subscription" /> was created by the event, to be inserted.</param>
/// <param name="Changed">Whether anything of the subscription changed, to be saved.</param>
/// <param name="Visible">Whether what the devices see changed, to be announced with <c>SubscriptionChanged</c>.</param>
/// <param name="AccountChanged">Whether the account's vault deletion date changed, to be saved with it.</param>
public sealed record SubscriptionEventResult(
    SubscriptionEventOutcome Outcome,
    Subscription? Subscription,
    bool IsNew,
    bool Changed,
    bool Visible,
    bool AccountChanged);

/// <summary>
///     Applies the provider's subscription events to an account's subscription (UC-75 step 3, FR-BL-04): the rules, with
///     nothing read or saved here. The provider decides everything about payment; the server follows its state.
/// </summary>
/// <remarks>
///     <para>
///         <b>States.</b> Active is <see cref="SubscriptionStatus.Active" />, or <see cref="SubscriptionStatus.Cancelled" />
///         while it is set to cancel at its period's end (UC-74 AF-01); past due is
///         <see cref="SubscriptionStatus.PastDue" /> (AF-05); suspended for an unpaid bill is
///         <see cref="SubscriptionStatus.Unpaid" />, which accepts no uploads and dates no deletion; cancelled ends the
///         subscription at once through <see cref="Subscription.End(Account, DateTimeOffset, DateTimeOffset, TimeSpan)" />,
///         the vault's retention starting then (UC-76). Any other state changes nothing.
///     </para>
///     <para>
///         <b>A scheduled change (UC-73)</b> is the server's record of a change the provider applies at the renewal. It is
///         cleared once an event shows the subscription on that plan and period, on another one, stopped, or renewed past
///         the renewal it waited for without it, as when the customer dropped it in the provider's customer area.
///     </para>
///     <para>
///         <b>Order (AF-03).</b> An event older than the last one applied is skipped: each event carries the whole
///         subscription, so the latest one is the truth. An ended subscription stays ended whatever arrives after.
///     </para>
///     <para>
///         <b>Another subscription.</b> An account holds one subscription. Events of another paid subscription replace it
///         only when it is not live: ended, or a grant, which a payment supersedes; never a live grant with a subscription
///         that ended.
///     </para>
/// </remarks>
public static class SubscriptionEvents
{
    /// <summary>
    ///     Applies <paramref name="subscriptionEvent" /> to <paramref name="current" />, the subscription of
    ///     <paramref name="account" /> (or none), at <paramref name="now" />.
    /// </summary>
    /// <param name="account">The account the event is about.</param>
    /// <param name="current">Its subscription, or <see langword="null" />.</param>
    /// <param name="subscriptionEvent">The event.</param>
    /// <param name="vaultRetention">How long the vault is kept once a subscription ends (UC-76).</param>
    /// <param name="now">The server's clock.</param>
    public static SubscriptionEventResult Apply(Account account, Subscription? current,
        ProviderSubscriptionEvent subscriptionEvent, TimeSpan vaultRetention, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(subscriptionEvent);

        var before = current is null ? null : State.Of(current);
        var vaultBefore = account.VaultDeletesAt;

        var (outcome, subscription) = ApplyEvent(account, current, subscriptionEvent, vaultRetention, now);

        var after = subscription is null ? null : State.Of(subscription);
        var changed = after is not null && after != before;
        var visible = changed && after!.Visible != before?.Visible;

        if (changed)
        {
            subscription!.UpdatedAt = now;
        }

        return new SubscriptionEventResult(outcome, subscription, current is null && subscription is not null, changed,
            visible, account.VaultDeletesAt != vaultBefore);
    }

    private static (SubscriptionEventOutcome, Subscription?) ApplyEvent(Account account, Subscription? current,
        ProviderSubscriptionEvent e, TimeSpan vaultRetention, DateTimeOffset now)
    {
        var held = current is not null && Holds(current, e.SubscriptionId);

        if (held && current!.Status == SubscriptionStatus.Ended)
        {
            return (SubscriptionEventOutcome.Ended, current);
        }

        if (!held && current is not null && current.IsLivePaid(now))
        {
            return (SubscriptionEventOutcome.OtherSubscription, current);
        }

        if (e.Choice is not { } choice)
        {
            return (SubscriptionEventOutcome.UnknownPrice, current);
        }

        if (StatusOf(e) is not { } status)
        {
            return (SubscriptionEventOutcome.UnknownStatus, current);
        }

        if (!held && status == SubscriptionStatus.Ended)
        {
            // A paid subscription that ended never takes a live grant's place: it is the one the grant replaced (UC-77).
            // Nor is one the server never held created only to end it.
            return current is { Source: SubscriptionSource.Grant } && current.AcceptsUploads(now)
                ? (SubscriptionEventOutcome.OtherSubscription, current)
                : (SubscriptionEventOutcome.Ended, current);
        }

        var subscription = Held(account, current, e.SubscriptionId);

        if (subscription.LastEventAt is { } last && e.OccurredAt < last)
        {
            return (SubscriptionEventOutcome.Older, subscription);
        }

        var before = new PlanChoice(subscription.Plan, subscription.Period ?? choice.Period);

        subscription.ProviderCustomerId = e.CustomerId ?? subscription.ProviderCustomerId;
        subscription.LastEventAt = e.OccurredAt;
        subscription.Plan = choice.Plan;
        subscription.Period = choice.Period;

        if (status == SubscriptionStatus.Ended)
        {
            subscription.End(account, e.OccurredAt, now, vaultRetention);

            return (SubscriptionEventOutcome.Applied, subscription);
        }

        subscription.Status = status;
        subscription.CurrentPeriodEndsAt = e.PeriodEndsAt ?? subscription.CurrentPeriodEndsAt;
        Reschedule(subscription, choice, before, e);

        if (status == SubscriptionStatus.Active)
        {
            account.VaultDeletesAt = null;
        }

        return (SubscriptionEventOutcome.Applied, subscription);
    }

    /// <summary>
    ///     What an event leaves of a scheduled change: cleared once the subscription has its plan and period, another one
    ///     than the one paid for, has stopped, or renewed past the renewal it waited for without it; kept otherwise.
    /// </summary>
    private static void Reschedule(Subscription subscription, PlanChoice choice, PlanChoice before,
        ProviderSubscriptionEvent e)
    {
        if (subscription.ScheduledChoice is not { } scheduled)
        {
            return;
        }

        if (choice == scheduled || choice != before || subscription.Status == SubscriptionStatus.Unpaid
            || (subscription.ScheduledAt is { } renewal && e.PeriodEndsAt is { } ends
                                                        && Microseconds(ends) > Microseconds(renewal)))
        {
            subscription.ClearSchedule();
        }
    }

    /// <summary>The status an event gives; <see langword="null" /> for a state Mosaic never sells.</summary>
    private static SubscriptionStatus? StatusOf(ProviderSubscriptionEvent e) => e.State switch
    {
        ProviderSubscriptionState.Active when e.CancelsAtPeriodEnd => SubscriptionStatus.Cancelled,
        ProviderSubscriptionState.Active => SubscriptionStatus.Active,
        ProviderSubscriptionState.PastDue => SubscriptionStatus.PastDue,
        ProviderSubscriptionState.Unpaid => SubscriptionStatus.Unpaid,
        ProviderSubscriptionState.Canceled => SubscriptionStatus.Ended,
        _ => null
    };

    private static bool Holds(Subscription subscription, string providerSubscriptionId) =>
        subscription.Source == SubscriptionSource.Paid && subscription.ProviderSubscriptionId == providerSubscriptionId;

    /// <summary>
    ///     The account's subscription for the provider's subscription <paramref name="providerSubscriptionId" />: the one
    ///     held, a new one, or the row of one that is no longer live, started afresh for it.
    /// </summary>
    private static Subscription Held(Account account, Subscription? current, string providerSubscriptionId)
    {
        if (current is not null && Holds(current, providerSubscriptionId))
        {
            return current;
        }

        var subscription = current ?? new Subscription { AccountId = account.Id };

        subscription.Source = SubscriptionSource.Paid;
        subscription.ProviderSubscriptionId = providerSubscriptionId;
        subscription.ProviderCustomerId = null;
        subscription.CurrentPeriodEndsAt = null;
        subscription.LastEventAt = null;
        subscription.ClearSchedule();

        return subscription;
    }

    /// <summary>Everything kept of a subscription but its update time, to tell whether an event changed it.</summary>
    private sealed record State(
        VisibleState Visible,
        string? ProviderSubscriptionId,
        string? ProviderCustomerId,
        DateTimeOffset? LastEventAt)
    {
        public static State Of(Subscription s) => new(
            new VisibleState(s.Source, s.Plan, s.Period, s.Status, Microseconds(s.CurrentPeriodEndsAt), s.ScheduledPlan,
                s.ScheduledPeriod, Microseconds(s.ScheduledAt)),
            s.ProviderSubscriptionId, s.ProviderCustomerId, Microseconds(s.LastEventAt));
    }

    /// <summary>
    ///     A time as PostgreSQL keeps it, to the microsecond: a subscription read back from the database is then equal to
    ///     the one an event leaves with the same times in finer ticks, and nothing is announced twice.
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
        DateTimeOffset? ScheduledAt);
}
