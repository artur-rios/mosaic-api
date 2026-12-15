using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Payments;

namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>A change of plan the server accepts (UC-73): what it moves to, when, and what Paddle is asked.</summary>
/// <param name="Target">The plan and period it moves to.</param>
/// <param name="Timing">Whether it applies at once or at the renewal.</param>
/// <param name="Renewal">The renewal of the period paid: when a scheduled change applies.</param>
/// <param name="Paddle">The change Paddle is asked to make, or to preview.</param>
public sealed record AcceptedPlanChange(PlanChoice Target, PlanChangeTiming Timing, DateTimeOffset Renewal,
    PaddleItemsChange Paddle);

/// <summary>Why a change of plan is refused, with what the app shows of it.</summary>
/// <param name="Message">The refusal, one of <see cref="SubscriptionMessages" />.</param>
/// <param name="Code">The refusal as the apps name it, such as <c>data-too-large</c>.</param>
/// <param name="StoredBytes">For <c>data-too-large</c>: what the account stores.</param>
/// <param name="QuotaBytes">For <c>data-too-large</c>: the smaller plan's storage.</param>
/// <param name="ExcessBytes">For <c>data-too-large</c>: what must be deleted first (AF-02).</param>
public sealed record PlanChangeRefusal(string Message, string Code, long? StoredBytes = null, long? QuotaBytes = null,
    long? ExcessBytes = null);

/// <summary>
///     Whether an account's subscription may move to a plan and period (UC-73), the same for the preview and the change:
///     only an active paid subscription changes, one change at a time, and a downgrade only when the data fits it (AF-02).
/// </summary>
public static class PlanChangeCheck
{
    /// <summary>
    ///     Checks the move of <paramref name="subscription" /> to <paramref name="plan" /> and <paramref name="period" />,
    ///     named as <c>GET /api/server</c> names them, for an account storing <paramref name="storedBytes" />.
    /// </summary>
    public static (AcceptedPlanChange? Change, PlanChangeRefusal? Refusal) Check(Subscription? subscription,
        long storedBytes, string? plan, string? period, PaddlePrices prices, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(prices);

        if (Named<Plan>(plan) is not { } targetPlan || Named<BillingPeriod>(period) is not { } targetPeriod
                                                    || prices.IdOf(new PlanChoice(targetPlan, targetPeriod)) is not { } priceId)
        {
            return Refuse(SubscriptionMessages.PlanInvalid, "plan-invalid");
        }

        var target = new PlanChoice(targetPlan, targetPeriod);

        if (subscription is null || subscription.Status == SubscriptionStatus.Ended || !subscription.AcceptsUploads(now))
        {
            return Refuse(SubscriptionMessages.NoPaidSubscription, "no-paid-subscription");
        }

        if (subscription.Source == SubscriptionSource.Grant)
        {
            return Refuse(SubscriptionMessages.GrantNotChangeable, "grant");
        }

        if (subscription.Status == SubscriptionStatus.PastDue)
        {
            return Refuse(SubscriptionMessages.SubscriptionPastDue, "subscription-past-due");
        }

        if (subscription.Status == SubscriptionStatus.Cancelled)
        {
            return Refuse(SubscriptionMessages.SubscriptionCancelled, "subscription-cancelled");
        }

        if (subscription is not { PaddleSubscriptionId: { } paddleId, Period: { } currentPeriod, CurrentPeriodEndsAt: { } renewal })
        {
            return Refuse(SubscriptionMessages.NoPaidSubscription, "no-paid-subscription");
        }

        if (subscription.ScheduledPlan is not null)
        {
            return Refuse(SubscriptionMessages.ChangeAlreadyScheduled, "change-scheduled");
        }

        var current = new PlanChoice(subscription.Plan, currentPeriod);

        if (target == current)
        {
            return Refuse(SubscriptionMessages.PlanUnchanged, "plan-current");
        }

        if (PlanChanges.ShrinksStorage(current.Plan, target.Plan)
            && PlanChanges.ExcessBytes(storedBytes, target.Plan) is { } excess)
        {
            return (null, new PlanChangeRefusal(SubscriptionMessages.DataTooLarge, "data-too-large", storedBytes,
                PlanCatalog.Of(target.Plan).StorageBytes, excess));
        }

        var timing = PlanChanges.TimingOf(current, target, subscription.PaysWithPix);
        var paddle = timing == PlanChangeTiming.Now
            ? new PaddleItemsChange(paddleId, priceId, PaddleBilling.ProratedImmediately)
            : new PaddleItemsChange(paddleId, priceId, PaddleBilling.DoNotBill,
                target.Period != current.Period ? renewal : null);

        return (new AcceptedPlanChange(target, timing, renewal, paddle), null);
    }

    /// <summary>
    ///     The change that tells Paddle to bill <paramref name="subscription" />'s scheduled change from its renewal
    ///     (UC-73 step 3), or, with <paramref name="undo" />, to bill its current plan again (AF-04): nothing billed now,
    ///     and the renewal kept when the period changes. <see langword="null" /> when there is none to tell, or a price is
    ///     not configured.
    /// </summary>
    public static PaddleItemsChange? NoticeOf(Subscription subscription, PaddlePrices prices, bool undo = false)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(prices);

        if (subscription is not
            {
                PaddleSubscriptionId: { } paddleId, Period: { } period, ScheduledChoice: { } scheduled,
                ScheduledAt: { } renewal
            })
        {
            return null;
        }

        var target = undo ? new PlanChoice(subscription.Plan, period) : scheduled;

        return prices.IdOf(target) is { } priceId
            ? new PaddleItemsChange(paddleId, priceId, PaddleBilling.DoNotBill,
                scheduled.Period != period ? renewal : null)
            : null;
    }

    private static (AcceptedPlanChange?, PlanChangeRefusal?) Refuse(string message, string code) =>
        (null, new PlanChangeRefusal(message, code));

    private static T? Named<T>(string? name) where T : struct, Enum =>
        Enum.GetValues<T>().Select(value => (T?)value).FirstOrDefault(value => value.ToString() == name);
}
