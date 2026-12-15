namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>
///     Marks ended an account's subscription that is past its end (UC-76 step 1, FR-BL-09): cancelled past the end of its
///     period paid, or a grant past its end date (<c>Subscription.IsPastEnd</c>). The daily <c>SubscriptionEndJob</c>
///     calls it for each; a full refund of the first payment ends a subscription through the same domain operation
///     (UC-75).
/// </summary>
/// <remarks>
///     <para>
///         The subscription and the account's vault deletion date, its end plus the retention, are saved in one
///         transaction, then the account's devices are told <c>SubscriptionChanged</c>. A notification saved meanwhile, a
///         renewal or a new subscription, meets the subscription's concurrency token: the subscription is read again and
///         decided anew, so a subscription no longer past its end stays as the notification left it.
///     </para>
///     <para>Nothing of the subscription or the account is logged (NFR-10).</para>
/// </remarks>
public interface ISubscriptionEnder
{
    /// <summary>Ends the subscription of the account <paramref name="accountId" /> if it is past its end; never throws for that.</summary>
    Task<SubscriptionEndOutcome> EndAsync(Guid accountId, CancellationToken cancellationToken);
}

/// <summary>What became of a subscription the daily job looked at.</summary>
public enum SubscriptionEndOutcome
{
    /// <summary>It was past its end, and is now ended with the vault's deletion dated.</summary>
    Ended,

    /// <summary>It is not past its end, ended already, or gone: nothing changed.</summary>
    NotDue,

    /// <summary>It could not be saved now: nothing changed, and the next run tries again.</summary>
    Unavailable
}
