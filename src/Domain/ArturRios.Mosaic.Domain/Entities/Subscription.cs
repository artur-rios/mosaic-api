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
    ///     paid (UC-74 AF-01). Never once ended.
    /// </summary>
    public bool AcceptsUploads(DateTimeOffset now) => Status switch
    {
        SubscriptionStatus.Active => Source == SubscriptionSource.Paddle || CurrentPeriodEndsAt is null
                                                                         || CurrentPeriodEndsAt > now,
        SubscriptionStatus.PastDue => true,
        SubscriptionStatus.Cancelled => CurrentPeriodEndsAt > now,
        _ => false
    };

    /// <summary>
    ///     Ends the subscription at <paramref name="now" /> (FR-BL-09, FR-BL-12): no upload is accepted from then on, a
    ///     scheduled change is dropped, Paddle is due to stop billing it, and the account's vault is kept for
    ///     <paramref name="vaultRetention" /> before it is deleted (UC-76).
    /// </summary>
    public void End(Account account, DateTimeOffset now, TimeSpan vaultRetention)
    {
        ArgumentNullException.ThrowIfNull(account);

        Status = SubscriptionStatus.Ended;
        CurrentPeriodEndsAt = now;
        ClearSchedule();
        PaddleCancelPending = Source == SubscriptionSource.Paddle && PaddleSubscriptionId is not null;
        UpdatedAt = now;
        account.VaultDeletesAt = now + vaultRetention;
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
