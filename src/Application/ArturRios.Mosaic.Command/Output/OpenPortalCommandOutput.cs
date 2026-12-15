using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     The links of a session of Paddle's customer portal (UC-74 step 1), which the app opens: the overview, and the pages
///     that cancel the subscription and update its payment method when Paddle answered them. Each lets its holder into the
///     customer's portal for a while: the server never logs or stores them.
/// </summary>
public class OpenPortalCommandOutput : CommandOutput
{
    /// <summary>The portal's overview: invoices, payment methods, the subscription.</summary>
    public string Overview { get; init; } = string.Empty;

    /// <summary>The page that cancels the subscription; <see langword="null" /> when Paddle answered none.</summary>
    public string? Cancel { get; init; }

    /// <summary>The page that updates the payment method; <see langword="null" /> when Paddle answered none.</summary>
    public string? UpdatePaymentMethod { get; init; }
}
