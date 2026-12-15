namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>
///     Cancels an account's Paddle subscription at once: when the account is closed (UC-08 step 4, FR-AC-15), before
///     anything of the account is deleted, so a closure whose subscription could not be cancelled deletes nothing and an
///     account is never left paying for a vault that is gone; and when the server ended the subscription after a refund
///     of its first payment (UC-75, FR-BL-12), so Paddle does not renew what the server ended.
/// </summary>
/// <remarks>
///     <para>
///         With payments on, <c>PaddleSubscriptionCanceller</c> asks Paddle; with them off no account has a subscription,
///         and <c>NoSubscriptionCanceller</c> has nothing to cancel.
///     </para>
///     <para>Only the account's public identifier is passed: it is the only account data Paddle ever sees.</para>
/// </remarks>
public interface ISubscriptionCanceller
{
    /// <summary>
    ///     Cancels the subscription of the account <paramref name="accountId" />, if it has one, at once. Answers whether
    ///     the account is left without a live subscription: <see langword="true" /> when it was cancelled or there was
    ///     none, <see langword="false" /> when Paddle could not cancel it now. An exception reads as <see langword="false" />.
    /// </summary>
    Task<bool> CancelAsync(Guid accountId, CancellationToken cancellationToken);
}
