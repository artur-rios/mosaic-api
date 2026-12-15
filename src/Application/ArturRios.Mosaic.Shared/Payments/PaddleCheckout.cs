namespace ArturRios.Mosaic.Shared.Payments;

/// <summary>
///     A checkout Paddle opened for a plan (UC-72 step 2): its transaction, and the address of Paddle's hosted checkout for
///     it, the default payment link with <c>_ptxn</c> set to the transaction (developer.paddle.com, <i>Default payment
///     link</i>). Nothing of the account but its public identifier went into it.
/// </summary>
/// <param name="TransactionId">Paddle's identifier of the transaction (<c>txn_…</c>).</param>
/// <param name="Url">Where the app opens Paddle's checkout for it.</param>
public sealed record PaddleCheckout(string TransactionId, Uri Url)
{
    /// <summary>
    ///     The key of <c>custom_data</c> that names the account a checkout is for, its public identifier: Paddle copies the
    ///     transaction's custom data to the subscription it creates, and the notifications carry it (UC-75 step 3).
    /// </summary>
    public const string AccountKey = "mosaic_account_id";
}
