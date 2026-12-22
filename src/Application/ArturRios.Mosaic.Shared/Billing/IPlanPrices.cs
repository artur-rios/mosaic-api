using ArturRios.Mosaic.Domain.Billing;

namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>An amount of a price, in the currency's minor unit (cents, centavos).</summary>
/// <param name="Currency">The ISO 4217 code, such as <c>BRL</c> or <c>USD</c>.</param>
/// <param name="Amount">The amount, in the currency's minor unit.</param>
public sealed record PriceAmountView(string Currency, long Amount);

/// <summary>The provider's price of a plan for a period, in every currency it is sold in.</summary>
/// <param name="Choice">The plan and period it sells.</param>
/// <param name="Amounts">Its amounts, one per currency.</param>
public sealed record PlanPrice(PlanChoice Choice, IReadOnlyList<PriceAmountView> Amounts);

/// <summary>
///     The plans' prices, as the payment provider's catalogue holds them (BR-62): the provider decides them, and the
///     server only shows them. Read through a cache, so a page of plans never waits on the provider each time.
/// </summary>
public interface IPlanPrices
{
    /// <summary>
    ///     Every plan's prices the provider lists; empty while they could never be read, or the server takes no payments.
    /// </summary>
    Task<IReadOnlyList<PlanPrice>> GetAsync(CancellationToken cancellationToken);
}
