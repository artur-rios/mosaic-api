using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Billing;

/// <summary>What granting an account a plan did (UC-77 steps 1–2).</summary>
public enum GrantOutcome
{
    /// <summary>The account has the plan, granted until the end given or with none.</summary>
    Granted,

    /// <summary>
    ///     The account pays for a plan through Paddle that still accepts uploads: active, past due, or cancelled within
    ///     the period paid (AF-03). Nothing changed.
    /// </summary>
    PaidSubscriptionLive,

    /// <summary>
    ///     The account's paid subscription ended, and Paddle has yet to confirm it stopped billing it (UC-75): replacing
    ///     it now would drop the daily retry. Nothing changed; the caller asks Paddle first.
    /// </summary>
    PaddleCancelPending
}

/// <summary>What a grant took the place of.</summary>
public enum GrantReplacement
{
    /// <summary>The account had no subscription.</summary>
    None,

    /// <summary>A grant: its plan and end are replaced.</summary>
    Grant,

    /// <summary>A paid subscription that no longer accepts uploads.</summary>
    Subscription
}

/// <summary>What removing an account's grant did (UC-77 step 4).</summary>
public enum GrantRemovalOutcome
{
    /// <summary>The grant ended now, as any subscription ends (UC-76).</summary>
    Removed,

    /// <summary>The account has no grant that accepts uploads: none, a paid subscription, or one already over.</summary>
    NoGrant
}

/// <summary>The outcome of a grant, and what the caller saves and announces.</summary>
/// <param name="Outcome">What was done.</param>
/// <param name="Subscription">The account's subscription after it; the one held when nothing changed.</param>
/// <param name="IsNew">Whether <paramref name="Subscription" /> was created by the grant, to be inserted.</param>
/// <param name="Replaced">What the grant took the place of.</param>
public sealed record GrantResult(GrantOutcome Outcome, Subscription? Subscription, bool IsNew, GrantReplacement Replaced);

/// <summary>
///     The Owner's grants (UC-77, FR-BL-11, BR-66): the rules, with nothing read or saved here. A grant is a subscription
///     like any other (System Requirements Document §4.9): <see cref="SubscriptionSource.Grant" />, active, without a
///     period, its end date, if any, in <see cref="Subscription.CurrentPeriodEndsAt" />, after which it ends as any
///     subscription does (UC-76).
/// </summary>
public static class SubscriptionGrants
{
    /// <summary>
    ///     Grants <paramref name="account" />, whose subscription is <paramref name="current" /> (or none), the plan
    ///     <paramref name="plan" /> until <paramref name="endsAt" />, or with no end, at <paramref name="now" />.
    /// </summary>
    /// <remarks>
    ///     A grant replaces the plan and end of a grant, and takes the place of a paid subscription that no longer accepts
    ///     uploads, on the same row: the account holds one subscription. It is refused while a paid subscription still
    ///     accepts uploads (AF-03), and while Paddle has yet to confirm it stopped billing an ended one. Like a new
    ///     subscription, it clears the vault's deletion date (UC-76 AF-01).
    /// </remarks>
    public static GrantResult Grant(Account account, Subscription? current, Plan plan, DateTimeOffset? endsAt,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(account);

        if (current is { Source: SubscriptionSource.Paddle } && current.AcceptsUploads(now))
        {
            return new GrantResult(GrantOutcome.PaidSubscriptionLive, current, false, GrantReplacement.None);
        }

        if (current is { PaddleCancelPending: true })
        {
            return new GrantResult(GrantOutcome.PaddleCancelPending, current, false, GrantReplacement.None);
        }

        var replaced = current switch
        {
            null => GrantReplacement.None,
            { Source: SubscriptionSource.Grant } => GrantReplacement.Grant,
            _ => GrantReplacement.Subscription
        };

        var subscription = current ?? new Subscription { AccountId = account.Id };

        subscription.Source = SubscriptionSource.Grant;
        subscription.Plan = plan;
        subscription.Period = null;
        subscription.Status = SubscriptionStatus.Active;
        subscription.CurrentPeriodEndsAt = endsAt;
        subscription.PaysWithPix = false;
        subscription.PaddleSubscriptionId = null;
        subscription.PaddleCustomerId = null;
        subscription.FirstPaidAt = null;
        subscription.FirstTransactionId = null;
        subscription.LastEventAt = null;
        subscription.LastPaymentAt = null;
        subscription.PaddleCancelPending = false;
        subscription.ClearSchedule();
        subscription.UpdatedAt = now;
        account.VaultDeletesAt = null;

        return new GrantResult(GrantOutcome.Granted, subscription, current is null, replaced);
    }

    /// <summary>
    ///     Removes the grant <paramref name="current" /> of <paramref name="account" /> at <paramref name="now" />: it ends
    ///     now through <see cref="Subscription.End(Account, DateTimeOffset, TimeSpan)" />, the one way a subscription ends,
    ///     and the vault is kept for <paramref name="vaultRetention" /> (UC-76). Only a grant that still accepts uploads is
    ///     removed; anything else is <see cref="GrantRemovalOutcome.NoGrant" />, and nothing changes.
    /// </summary>
    public static GrantRemovalOutcome Remove(Account account, Subscription? current, DateTimeOffset now,
        TimeSpan vaultRetention)
    {
        ArgumentNullException.ThrowIfNull(account);

        if (current is not { Source: SubscriptionSource.Grant } || !current.AcceptsUploads(now))
        {
            return GrantRemovalOutcome.NoGrant;
        }

        current.End(account, now, vaultRetention);

        return GrantRemovalOutcome.Removed;
    }
}
