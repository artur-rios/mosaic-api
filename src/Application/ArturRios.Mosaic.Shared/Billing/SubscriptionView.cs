using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>
///     An account's subscription as its devices see it, in <c>SubscriptionChanged</c> (System Requirements Document
///     §5.8) and <c>GET /api/subscription</c> alike: never Paddle's identifiers or anything of a payment.
/// </summary>
/// <param name="Source"><c>Paddle</c> or <c>Grant</c>.</param>
/// <param name="Plan"><c>Sync</c>, <c>SyncPlus</c> or <c>SyncPro</c>.</param>
/// <param name="Period"><c>Monthly</c> or <c>Yearly</c>; <see langword="null" /> for a grant.</param>
/// <param name="Status"><c>Active</c>, <c>PastDue</c>, <c>Cancelled</c> or <c>Ended</c>.</param>
/// <param name="Active">Whether the server accepts the account's uploads now (FR-BL-02).</param>
/// <param name="CurrentPeriodEndsAt">When the period paid renews or ends; a grant's end date, if any.</param>
/// <param name="ScheduledChange">A change waiting for the renewal (UC-73); <see langword="null" /> without one.</param>
/// <param name="PaysWithPix">Whether it is paid with Pix, where an upgrade waits for the renewal (BR-63).</param>
public sealed record SubscriptionView(
    string Source,
    string Plan,
    string? Period,
    string Status,
    bool Active,
    DateTimeOffset? CurrentPeriodEndsAt,
    ScheduledChangeView? ScheduledChange,
    bool PaysWithPix)
{
    /// <summary>
    ///     The view of <paramref name="subscription" /> at <paramref name="now" />. A scheduled downgrade the account's
    ///     <paramref name="storedBytes" /> no longer fit says by how much once its renewal is within
    ///     <paramref name="downgradeWarning" /> (UC-73 AF-03, FR-BL-07). One past its end
    ///     (<see cref="Subscription.IsPastEnd" />) shows as <c>Ended</c> before the daily job marks it so (UC-76 step 1),
    ///     the job's change then showing nothing new.
    /// </summary>
    public static SubscriptionView Of(Subscription subscription, DateTimeOffset now, long storedBytes,
        TimeSpan downgradeWarning)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        return new SubscriptionView(
            subscription.Source.ToString(),
            subscription.Plan.ToString(),
            subscription.Period?.ToString(),
            (subscription.IsPastEnd(now) ? SubscriptionStatus.Ended : subscription.Status).ToString(),
            subscription.AcceptsUploads(now),
            subscription.CurrentPeriodEndsAt,
            subscription.ScheduledPlan is { } plan
                ? new ScheduledChangeView(plan.ToString(), subscription.ScheduledPeriod?.ToString(),
                    subscription.ScheduledAt ?? subscription.CurrentPeriodEndsAt,
                    ExcessBytes(subscription, now, storedBytes, downgradeWarning))
                : null,
            subscription.PaysWithPix);
    }

    /// <summary>
    ///     What must be deleted for the data to fit a scheduled downgrade whose renewal is within
    ///     <paramref name="warning" /> of <paramref name="now" />; <see langword="null" /> when it fits, is no downgrade, or
    ///     is further away.
    /// </summary>
    public static long? ExcessBytes(Subscription subscription, DateTimeOffset now, long storedBytes, TimeSpan warning)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        return subscription.ScheduledPlan is { } plan
               && (subscription.ScheduledAt ?? subscription.CurrentPeriodEndsAt) is { } renewal
               && renewal - now <= warning
               && PlanChanges.ShrinksStorage(subscription.Plan, plan)
            ? PlanChanges.ExcessBytes(storedBytes, plan)
            : null;
    }
}

/// <summary>A change waiting for the renewal: the plan and period it moves to, and when.</summary>
/// <param name="Plan">The plan it moves to.</param>
/// <param name="Period">The period it moves to.</param>
/// <param name="EffectiveAt">When it applies: the renewal.</param>
/// <param name="ExcessBytes">
///     How much must be deleted for the data to fit the smaller plan, once the renewal is close (UC-73 AF-03);
///     <see langword="null" /> otherwise.
/// </param>
public sealed record ScheduledChangeView(string Plan, string? Period, DateTimeOffset? EffectiveAt, long? ExcessBytes = null);
