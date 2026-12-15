using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     An account's subscription on the hosted server (System Requirements Document §4.9): at most one per account, paid
///     through Paddle and changed only by its notifications (UC-75, BR-67), or granted by the Owner (UC-77).
/// </summary>
/// <remarks>
///     Beyond §4.9 it keeps what applying Paddle's notifications needs: the first payment's transaction, so a refund is
///     known to be of the first payment (FR-BL-12); when the last subscription event and the last payment it applied
///     occurred, so an older notification never overwrites a newer one (UC-75 AF-03); and whether Paddle still has to be
///     told to stop billing a subscription the server ended.
/// </remarks>
public class Subscription : Entity<long>
{
    public long AccountId { get; set; }

    public Account Account { get; set; } = null!;

    public SubscriptionSource Source { get; set; }

    public Plan Plan { get; set; }

    /// <summary>Monthly or yearly; none for a grant.</summary>
    public BillingPeriod? Period { get; set; }

    public SubscriptionStatus Status { get; set; }

    /// <summary>Whether the last payment was made with Pix, where an upgrade waits for the renewal (BR-63).</summary>
    public bool PaysWithPix { get; set; }

    /// <summary>Paddle's identifier of the subscription (<c>sub_…</c>). Unique.</summary>
    public string? PaddleSubscriptionId { get; set; }

    /// <summary>Paddle's identifier of the customer (<c>ctm_…</c>).</summary>
    public string? PaddleCustomerId { get; set; }

    /// <summary>
    ///     When the period paid ends: the renewal of an active subscription, the end of a cancelled one; a grant's end
    ///     date, if it has one.
    /// </summary>
    public DateTimeOffset? CurrentPeriodEndsAt { get; set; }

    /// <summary>
    ///     A change waiting for the renewal (UC-73): a downgrade, a shorter period, or any change paid with Pix. The
    ///     server's own: Paddle has no plan change at renewal, and is told shortly before it (<see cref="ScheduledSentAt" />).
    /// </summary>
    public Plan? ScheduledPlan { get; set; }

    /// <summary>The period of <see cref="ScheduledPlan" />.</summary>
    public BillingPeriod? ScheduledPeriod { get; set; }

    /// <summary>The plan and period scheduled for the renewal; <see langword="null" /> without a scheduled change.</summary>
    public PlanChoice? ScheduledChoice =>
        ScheduledPlan is { } plan && ScheduledPeriod is { } period ? new PlanChoice(plan, period) : null;

    /// <summary>The renewal <see cref="ScheduledPlan" /> waits for: the end of the period paid when it was scheduled.</summary>
    public DateTimeOffset? ScheduledAt { get; set; }

    /// <summary>
    ///     When the server began telling Paddle to bill <see cref="ScheduledPlan" /> from the renewal; set before the call,
    ///     so a lost answer still keeps the current plan until the renewal, and cleared only when Paddle refused it.
    /// </summary>
    public DateTimeOffset? ScheduledSentAt { get; set; }

    /// <summary>When the first payment was made: the 14-day refund window starts then (BR-68).</summary>
    public DateTimeOffset? FirstPaidAt { get; set; }

    /// <summary>Paddle's identifier of the first payment's transaction (<c>txn_…</c>), the one a refund ends.</summary>
    public string? FirstTransactionId { get; set; }

    /// <summary>When the last subscription event applied occurred at Paddle (UC-75 AF-03).</summary>
    public DateTimeOffset? LastEventAt { get; set; }

    /// <summary>When the last payment applied was billed, which <see cref="PaysWithPix" /> follows.</summary>
    public DateTimeOffset? LastPaymentAt { get; set; }

    /// <summary>
    ///     Whether the server ended the subscription and Paddle has yet to confirm it stopped billing it: retried until it
    ///     does.
    /// </summary>
    public bool PaddleCancelPending { get; set; }

    /// <summary>When the row last changed. A concurrency token: two notifications never both apply over one state.</summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    ///     Whether the account's uploads are accepted at <paramref name="now" /> (FR-BL-02): while active (a grant until
    ///     its end date, if any), past due while Paddle retries (UC-75 AF-05), or cancelled until the end of the period
    ///     paid (UC-74 AF-01). Never once ended, or once past its end (<see cref="IsPastEnd" />).
    /// </summary>
    public bool AcceptsUploads(DateTimeOffset now) => Status != SubscriptionStatus.Ended && !IsPastEnd(now);

    /// <summary>
    ///     Whether the subscription is over at <paramref name="now" /> without being marked ended yet (UC-76 step 1): a
    ///     cancelled one past the end of its period paid, or a grant past its end date. The one rule the uploads, what the
    ///     devices are shown, and the daily job that marks it <see cref="SubscriptionStatus.Ended" /> all follow.
    /// </summary>
    /// <remarks>
    ///     A past-due subscription is never past its end here, however long Paddle retries: it syncs until Paddle ends it
    ///     (UC-75 AF-05), whose cancellation makes it cancelled.
    /// </remarks>
    public bool IsPastEnd(DateTimeOffset now) => Status switch
    {
        SubscriptionStatus.Cancelled => CurrentPeriodEndsAt is not { } paid || paid <= now,
        SubscriptionStatus.Active => Source == SubscriptionSource.Grant && CurrentPeriodEndsAt is { } end && end <= now,
        _ => false
    };

    /// <summary>
    ///     When a subscription past its end at <paramref name="now" /> (<see cref="IsPastEnd" />) ended: the end of its
    ///     period paid, or of its grant; for a cancelled one that never had a period end, when it was last changed.
    ///     <see langword="null" /> while it is not past its end.
    /// </summary>
    public DateTimeOffset? PastEndAt(DateTimeOffset now) => IsPastEnd(now) ? CurrentPeriodEndsAt ?? UpdatedAt : null;

    /// <summary>
    ///     When the account's vault is deleted (FR-BL-09, FR-BL-10): the date the account holds once the subscription
    ///     ended, or, for one past its end that the daily job has yet to mark ended, the date that job will set, so the
    ///     devices are shown the same date before and after it runs. <see langword="null" /> while there is none.
    /// </summary>
    public static DateTimeOffset? VaultDeletionDate(Account account, Subscription? subscription, DateTimeOffset now,
        TimeSpan vaultRetention)
    {
        ArgumentNullException.ThrowIfNull(account);

        return account.VaultDeletesAt
               ?? (subscription?.PastEndAt(now) is { } ended ? ended + vaultRetention : null);
    }

    /// <summary>
    ///     Ends the subscription at <paramref name="now" /> (FR-BL-09, FR-BL-12), as a full refund of its first payment
    ///     does: no upload is accepted from then on, a scheduled change is dropped, Paddle is due to stop billing it, and
    ///     the account's vault is kept for <paramref name="vaultRetention" /> before it is deleted (UC-76).
    /// </summary>
    public void End(Account account, DateTimeOffset now, TimeSpan vaultRetention) =>
        End(account, now, now, vaultRetention, Source == SubscriptionSource.Paddle && PaddleSubscriptionId is not null);

    /// <summary>
    ///     Marks ended a subscription past its end at <paramref name="now" /> (UC-76 step 1): it ended at
    ///     <see cref="PastEndAt" />, and the vault is kept for <paramref name="vaultRetention" /> from then. Paddle has
    ///     cancelled such a subscription itself, and a grant has nothing to cancel. Answers whether it was past its end;
    ///     nothing changes when it was not.
    /// </summary>
    public bool EndPastItsEnd(Account account, DateTimeOffset now, TimeSpan vaultRetention)
    {
        if (PastEndAt(now) is not { } ended)
        {
            return false;
        }

        End(account, ended, now, vaultRetention, PaddleCancelPending);

        return true;
    }

    /// <summary>
    ///     The one way a subscription ends: ended at <paramref name="endedAt" />, its schedule dropped, and the vault's
    ///     deletion dated from then unless the account already holds a date.
    /// </summary>
    private void End(Account account, DateTimeOffset endedAt, DateTimeOffset now, TimeSpan vaultRetention,
        bool paddleCancelPending)
    {
        ArgumentNullException.ThrowIfNull(account);

        Status = SubscriptionStatus.Ended;
        CurrentPeriodEndsAt = endedAt;
        ClearSchedule();
        PaddleCancelPending = paddleCancelPending;
        UpdatedAt = now;
        account.VaultDeletesAt ??= endedAt + vaultRetention;
    }

    /// <summary>
    ///     Schedules <paramref name="choice" /> for the renewal at <paramref name="renewal" /> (UC-73 step 3, AF-01); Paddle
    ///     is yet to be told.
    /// </summary>
    public void Schedule(PlanChoice choice, DateTimeOffset renewal)
    {
        ArgumentNullException.ThrowIfNull(choice);

        ScheduledPlan = choice.Plan;
        ScheduledPeriod = choice.Period;
        ScheduledAt = renewal;
        ScheduledSentAt = null;
    }

    /// <summary>Drops the scheduled change (UC-73 AF-04), as when it applied or the subscription stopped.</summary>
    public void ClearSchedule()
    {
        ScheduledPlan = null;
        ScheduledPeriod = null;
        ScheduledAt = null;
        ScheduledSentAt = null;
    }
}
