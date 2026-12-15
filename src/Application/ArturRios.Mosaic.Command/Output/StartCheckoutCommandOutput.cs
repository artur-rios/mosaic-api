using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     The checkout started (UC-72 step 2): Paddle's transaction, and the address of Paddle's checkout for it, which the
///     app opens.
/// </summary>
public class StartCheckoutCommandOutput : CommandOutput
{
    /// <summary>Paddle's identifier of the transaction the checkout pays (<c>txn_…</c>).</summary>
    public string TransactionId { get; init; } = string.Empty;

    /// <summary>Where the app opens Paddle's checkout: the default payment link with <c>_ptxn</c>.</summary>
    public string CheckoutUrl { get; init; } = string.Empty;
}
