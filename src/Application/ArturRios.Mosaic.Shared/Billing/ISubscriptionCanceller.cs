namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>
///     Cancels an account's Paddle subscription when the account is closed (UC-08 step 4, FR-AC-15), before anything of
///     the account is deleted: a closure whose subscription could not be cancelled deletes nothing, so an account is
///     never left paying for a vault that is gone.
/// </summary>
/// <remarks>
///     <para>
///         Subscriptions arrive with billing (M-09): until then no account has one, and the server registers
///         <c>NoSubscriptionCanceller</c>, which has nothing to cancel. The closure already calls this interface first,
///         so billing replaces only that registration.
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
