namespace ArturRios.Mosaic.Shared.Payments;

/// <summary>
///     A session of Paddle's customer portal for an account's customer and subscription (UC-74 step 1): the portal's
///     overview, and the links straight to cancelling the subscription and to updating its payment method, when Paddle
///     answered them (developer.paddle.com, API reference: <i>Create a customer portal session</i>). Each carries a token
///     that lets its holder into the customer's portal for a while: they are answered to the device that asked, and never
///     logged or stored.
/// </summary>
/// <param name="Overview">The portal's overview: invoices, payment methods and subscriptions.</param>
/// <param name="Cancel">The page that cancels the subscription; <see langword="null" /> when Paddle answered none.</param>
/// <param name="UpdatePaymentMethod">
///     The page that updates the subscription's payment method; <see langword="null" /> when Paddle answered none.
/// </param>
public sealed record PaddlePortalSession(Uri Overview, Uri? Cancel, Uri? UpdatePaymentMethod)
{
    /// <summary>
    ///     The hosts of Paddle's customer portal, live and sandbox: <c>customer-portal.paddle.com</c> is the host of every
    ///     link Paddle's documentation shows, and the sandbox's is named as Paddle names its other sandbox hosts
    ///     (<c>sandbox-api.paddle.com</c>), which the Owner confirms once before the hosted service opens (README).
    /// </summary>
    public static readonly IReadOnlyList<string> Hosts = ["customer-portal.paddle.com", "sandbox-customer-portal.paddle.com"];

    /// <summary>The longest portal link accepted: each carries a long token, still far shorter than this.</summary>
    public const int MaximumLength = 4096;
}
