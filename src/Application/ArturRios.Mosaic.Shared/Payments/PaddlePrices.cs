using ArturRios.Mosaic.Domain.Billing;

namespace ArturRios.Mosaic.Shared.Payments;

/// <summary>
///     Paddle's price identifiers and the plan and period each sells, from <c>MOSAIC_PADDLE_PRICE_&lt;PLAN&gt;_&lt;PERIOD&gt;</c>
///     (Operations &amp; Infrastructure Document §3): how a notification's price becomes a plan (UC-75 step 3). Empty with
///     payments off.
/// </summary>
public sealed class PaddlePrices(IReadOnlyDictionary<string, PlanChoice> prices)
{
    public static PaddlePrices None { get; } = new(new Dictionary<string, PlanChoice>());

    public IReadOnlyDictionary<string, PlanChoice> ById { get; } = prices;

    /// <summary>The price identifier that sells <paramref name="choice" /> (UC-72 step 2); null when none does.</summary>
    public string? IdOf(PlanChoice choice) =>
        ById.Where(price => price.Value == choice).Select(price => price.Key).FirstOrDefault();
}
