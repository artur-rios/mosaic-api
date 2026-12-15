namespace ArturRios.Mosaic.Shared.Payments;

/// <summary>
///     What the web host's checkout page needs to open Paddle's checkout (UC-72 step 2), both public values: Paddle's
///     environment, <c>sandbox</c> or <c>production</c> (<c>MOSAIC_PADDLE_ENVIRONMENT</c>), and the client-side token
///     (<c>MOSAIC_PADDLE_CLIENT_TOKEN</c>), which Paddle limits to opening checkouts and previewing prices. Answered by
///     <c>GET /api/server</c>; <see cref="None" /> with payments off.
/// </summary>
/// <param name="Environment"><c>sandbox</c> or <c>production</c>.</param>
/// <param name="ClientToken">Paddle's client-side token.</param>
public sealed record PaddleCheckoutSettings(string Environment, string ClientToken)
{
    public const string Sandbox = "sandbox";
    public const string Production = "production";

    /// <summary>Payments off: there is no checkout.</summary>
    public static PaddleCheckoutSettings None { get; } = new(string.Empty, string.Empty);

    public bool Enabled => ClientToken.Length > 0;
}
