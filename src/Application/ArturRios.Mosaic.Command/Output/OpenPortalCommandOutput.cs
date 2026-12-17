using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     A session of the payment provider's customer area (UC-74 step 1), which the app opens: there the User sees the
///     invoices, changes the card, and cancels the subscription. The link lets its holder into the customer's area for a
///     while: the server never logs or stores it.
/// </summary>
public class OpenPortalCommandOutput : CommandOutput
{
    /// <summary>The customer area's address.</summary>
    public string Url { get; init; } = string.Empty;
}
