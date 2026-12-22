using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     An account's subscription on the hosted server (System Requirements Document §4.9): at most one per account, paid
///     through the payment provider and changed only by its events (UC-75, BR-67), or granted by the Owner (UC-77).
/// </summary>
/// <remarks>
///     Beyond §4.9 it keeps when the last event applied occurred, so an older event never overwrites a newer one (UC-75
///     AF-03), and the change of plan the server asked the provider to make at the renewal (UC-73), which the provider's
///     events do not show until it applies.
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

    /// <summary>The provider's identifier of the subscription. Unique.</summary>
    public string? ProviderSubscriptionId { get; set; }

    /// <summary>The provider's identifier of the customer, which opens its customer area (UC-74).</summary>
    public string? ProviderCustomerId { get; set; }

    /// <summary>
    ///     When the period paid ends: the renewal of an active subscription, the end of a cancelled one; a grant's end
    ///     date, if it has one; when an ended one ended.
    /// </summary>
    public DateTimeOffset? CurrentPeriodEndsAt { get; set; }

    /// <summary>
    ///     A change the provider applies at the renewal (UC-73): a smaller plan, or a shorter period. The server's record of
    ///     what it asked for, cleared once an event shows it applied or dropped.
    /// </summary>
    public Plan? ScheduledPlan { get; set; }

    /// <summary>The period of <see cref="ScheduledPlan" />.</summary>
    public BillingPeriod? ScheduledPeriod { get; set; }

    /// <summary>The plan and period scheduled for the renewal; <see langword="null" /> without a scheduled change.</summary>
    public PlanChoice? ScheduledChoice =>
        ScheduledPlan is { } plan && ScheduledPeriod is { } period ? new PlanChoice(plan, period) : null;

    /// <summary>The renewal <see cref="ScheduledPlan" /> waits for: the end of the period paid when it was scheduled.</summary>
    public DateTimeOffset? ScheduledAt { get; set; }

    /// <summary>When the last subscription event applied occurred at the provider (UC-75 AF-03).</summary>
    public DateTimeOffset? LastEventAt { get; set; }

    /// <summary>When the row last changed. A concurrency token: two events never both apply over one state.</summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    ///     Whether the account's uploads are accepted at <paramref name="now" /> (FR-BL-02): while active (a grant until
    ///     its end date, if any), past due while the provider retries (UC-75 AF-05), or cancelled until the provider ends
    ///     it (UC-74 AF-01). Never once ended or unpaid, nor once a grant is past its end (<see cref="IsPastEnd" />).
    /// </summary>
    public bool AcceptsUploads(DateTimeOffset now) =>
        Status is not (SubscriptionStatus.Ended or SubscriptionStatus.Unpaid) && !IsPastEnd(now);

    /// <summary>
    ///     Whether the account pays for a subscription the provider may still bill: paid, and neither ended nor past its
    ///     end. An unpaid one counts, since paying its bill makes it active again.
    /// </summary>
    public bool IsLivePaid(DateTimeOffset now) =>
        Source == SubscriptionSource.Paid && (Status == SubscriptionStatus.Unpaid || AcceptsUploads(now));

    /// <summary>
    ///     Whether the subscription is over at <paramref name="now" /> without being marked ended yet (UC-76 step 1): a
    ///     grant past its end date. The one rule the uploads, what the devices are shown, and the daily job that marks it
    ///     <see cref="SubscriptionStatus.Ended" /> all follow.
    /// </summary>
    /// <remarks>
    ///     A paid subscription is never past its end by the server's clock: it ends when the provider says so (UC-75), a
    ///     cancelled one at the end of its period, and the daily job reads back from it a cancelled, past-due or unpaid one
    ///     the provider has not told of.
    /// </remarks>
    public bool IsPastEnd(DateTimeOffset now) =>
        Source == SubscriptionSource.Grant && Status == SubscriptionStatus.Active && CurrentPeriodEndsAt is { } end &&
        end <= now;

    /// <summary>
    ///     When a grant past its end at <paramref name="now" /> (<see cref="IsPastEnd" />) ended: its end date.
    ///     <see langword="null" /> while it is not past its end.
    /// </summary>
    public DateTimeOffset? PastEndAt(DateTimeOffset now) => IsPastEnd(now) ? CurrentPeriodEndsAt : null;

    /// <summary>
    ///     When the account's vault is deleted (FR-BL-09, FR-BL-10): the date the account holds once the subscription
    ///     ended, or, for a grant past its end that the daily job has yet to mark ended, the date that job will set, so the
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
    ///     Ends the subscription at <paramref name="now" />, as removing a grant does (UC-77): no upload is accepted from
    ///     then on, a scheduled change is dropped, and the account's vault is kept for <paramref name="vaultRetention" />
    ///     before it is deleted (UC-76).
    /// </summary>
    public void End(Account account, DateTimeOffset now, TimeSpan vaultRetention) =>
        End(account, now, now, vaultRetention);

    /// <summary>
    ///     The one way a subscription ends (UC-76): ended at <paramref name="endedAt" />, as the provider reported, its
    ///     schedule dropped, and the vault's deletion dated from then unless the account already holds a date.
    /// </summary>
    public void End(Account account, DateTimeOffset endedAt, DateTimeOffset now, TimeSpan vaultRetention)
    {
        ArgumentNullException.ThrowIfNull(account);

        Status = SubscriptionStatus.Ended;
        CurrentPeriodEndsAt = endedAt;
        ClearSchedule();
        UpdatedAt = now;
        account.VaultDeletesAt ??= endedAt + vaultRetention;
    }

    /// <summary>
    ///     Marks ended a grant past its end at <paramref name="now" /> (UC-76 step 1): it ended at <see cref="PastEndAt" />,
    ///     and the vault is kept for <paramref name="vaultRetention" /> from then. Answers whether it was past its end;
    ///     nothing changes when it was not.
    /// </summary>
    public bool EndPastItsEnd(Account account, DateTimeOffset now, TimeSpan vaultRetention)
    {
        if (PastEndAt(now) is not { } ended)
        {
            return false;
        }

        End(account, ended, now, vaultRetention);

        return true;
    }

    /// <summary>
    ///     Marks ended a paid subscription cancelled, past due or unpaid, once the provider answers that it ended it (UC-76
    ///     step 1, FR-BL-16): a cancelled one ended at the end of its period; a past-due or unpaid one at
    ///     <paramref name="now" />, so its vault gets the whole of <paramref name="vaultRetention" /> however long it was
    ///     suspended (FR-BL-09, BR-70). Answers whether it was such a subscription; nothing changes when it was not.
    /// </summary>
    public bool EndAsProviderEnded(Account account, DateTimeOffset now, TimeSpan vaultRetention)
    {
        if (Source != SubscriptionSource.Paid)
        {
            return false;
        }

        switch (Status)
        {
            case SubscriptionStatus.Cancelled:
                End(account, CurrentPeriodEndsAt ?? now, now, vaultRetention);

                return true;
            case SubscriptionStatus.PastDue or SubscriptionStatus.Unpaid:
                End(account, now, vaultRetention);

                return true;
            default:
                return false;
        }
    }

    /// <summary>Records <paramref name="choice" />, which the provider applies at the renewal at <paramref name="renewal" /> (UC-73).</summary>
    public void Schedule(PlanChoice choice, DateTimeOffset renewal)
    {
        ArgumentNullException.ThrowIfNull(choice);

        ScheduledPlan = choice.Plan;
        ScheduledPeriod = choice.Period;
        ScheduledAt = renewal;
    }

    /// <summary>Drops the scheduled change (UC-73 AF-04), as when it applied or the subscription stopped.</summary>
    public void ClearSchedule()
    {
        ScheduledPlan = null;
        ScheduledPeriod = null;
        ScheduledAt = null;
    }
}
