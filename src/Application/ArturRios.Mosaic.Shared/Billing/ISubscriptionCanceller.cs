namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>
///     Cancels an account's paid subscription at once when the account is closed (UC-08 step 4, FR-AC-15), before
///     anything of the account is deleted, so a closure whose subscription could not be cancelled deletes nothing and an
///     account is never left paying for a vault that is gone.
/// </summary>
/// <remarks>
///     <para>
///         With payments on, <c>BillingSubscriptionCanceller</c> asks the payment provider; with them off no account has a
///         paid subscription, and there is nothing to cancel.
///     </para>
///     <para>Only the provider's identifier of the subscription is passed, and nothing of the account.</para>
/// </remarks>
public interface ISubscriptionCanceller
{
    /// <summary>
    ///     Cancels the paid subscription of the account <paramref name="accountId" />, if it has one, at once. Answers
    ///     whether the account is left without a live subscription: <see langword="true" /> when it was cancelled or there
    ///     was none, <see langword="false" /> when the provider could not cancel it now. An exception reads as
    ///     <see langword="false" />.
    /// </summary>
    Task<bool> CancelAsync(Guid accountId, CancellationToken cancellationToken);
}
