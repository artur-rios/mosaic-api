using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;

namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>A change of plan the server accepts (UC-73): what it moves to, and when.</summary>
/// <param name="Current">The plan and period it moves from.</param>
/// <param name="Target">The plan and period it moves to.</param>
/// <param name="Timing">Whether the provider applies it at once or at the renewal.</param>
/// <param name="Renewal">The renewal of the period paid: when a change for the renewal applies.</param>
/// <param name="SubscriptionId">The provider's identifier of the subscription to change.</param>
public sealed record AcceptedPlanChange(PlanChoice Current, PlanChoice Target, PlanChangeTiming Timing,
    DateTimeOffset Renewal, string SubscriptionId);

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
        long storedBytes, string? plan, string? period, DateTimeOffset now)
    {
        if (BillingPlans.Named(plan, period) is not { } target)
        {
            return Refuse(SubscriptionMessages.PlanInvalid, "plan-invalid");
        }

        if (subscription is null || subscription.Status == SubscriptionStatus.Ended
                                 || (subscription.Source == SubscriptionSource.Grant && !subscription.AcceptsUploads(now)))
        {
            return Refuse(SubscriptionMessages.NoPaidSubscription, "no-paid-subscription");
        }

        if (subscription.Source == SubscriptionSource.Grant)
        {
            return Refuse(SubscriptionMessages.GrantNotChangeable, "grant");
        }

        switch (subscription.Status)
        {
            case SubscriptionStatus.PastDue:
                return Refuse(SubscriptionMessages.SubscriptionPastDue, "subscription-past-due");
            case SubscriptionStatus.Unpaid:
                return Refuse(SubscriptionMessages.SubscriptionUnpaid, "subscription-unpaid");
            case SubscriptionStatus.Cancelled:
                return Refuse(SubscriptionMessages.SubscriptionCancelled, "subscription-cancelled");
        }

        if (subscription is not
            {
                ProviderSubscriptionId: { } subscriptionId, Period: { } currentPeriod, CurrentPeriodEndsAt: { } renewal
            })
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

        return (new AcceptedPlanChange(current, target, PlanChanges.TimingOf(current, target), renewal, subscriptionId),
            null);
    }

    private static (AcceptedPlanChange?, PlanChangeRefusal?) Refuse(string message, string code) =>
        (null, new PlanChangeRefusal(message, code));
}
