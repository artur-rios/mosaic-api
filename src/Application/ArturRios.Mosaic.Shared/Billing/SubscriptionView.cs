using ArturRios.Mosaic.Domain.Entities;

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
/// <param name="ScheduledChange">A downgrade waiting for the renewal (UC-73); <see langword="null" /> without one.</param>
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
    /// <summary>The view of <paramref name="subscription" /> at <paramref name="now" />.</summary>
    public static SubscriptionView Of(Subscription subscription, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        return new SubscriptionView(
            subscription.Source.ToString(),
            subscription.Plan.ToString(),
            subscription.Period?.ToString(),
            subscription.Status.ToString(),
            subscription.AcceptsUploads(now),
            subscription.CurrentPeriodEndsAt,
            subscription.ScheduledPlan is { } plan
                ? new ScheduledChangeView(plan.ToString(), subscription.ScheduledPeriod?.ToString(),
                    subscription.CurrentPeriodEndsAt)
                : null,
            subscription.PaysWithPix);
    }
}

/// <summary>A change waiting for the renewal: the plan and period it moves to, and when.</summary>
/// <param name="Plan">The plan it moves to.</param>
/// <param name="Period">The period it moves to.</param>
/// <param name="EffectiveAt">When it applies: the renewal.</param>
public sealed record ScheduledChangeView(string Plan, string? Period, DateTimeOffset? EffectiveAt);
