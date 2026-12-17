using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     The checkout started (UC-72 step 2): the payment provider's checkout, and the address of its page, which the app
///     opens.
/// </summary>
public class StartCheckoutCommandOutput : CommandOutput
{
    /// <summary>The provider's identifier of the checkout.</summary>
    public string CheckoutId { get; init; } = string.Empty;

    /// <summary>Where the app opens the provider's checkout page.</summary>
    public string CheckoutUrl { get; init; } = string.Empty;
}
