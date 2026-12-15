using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Billing;

/// <summary>A plan's price for one period, as shown before checkout: in US cents and in Brazilian centavos.</summary>
/// <param name="Period">Monthly or yearly.</param>
/// <param name="UsdCents">The price in US dollars, in cents, before tax: Paddle adds the tax where it is due (BR-62).</param>
/// <param name="BrlCents">The price in Brazilian reais, in centavos.</param>
public sealed record PlanPrice(BillingPeriod Period, long UsdCents, long BrlCents);

/// <summary>A plan's limits and prices (System Requirements Document §4.9.1).</summary>
/// <param name="Plan">The plan.</param>
/// <param name="StorageBytes">The most an account on the plan may store, in bytes (powers of 1024: 1 GB is 1024³ bytes).</param>
/// <param name="ItemBytes">The largest item an account on the plan may upload, in bytes (powers of 1024).</param>
/// <param name="Prices">The monthly price, then the yearly one.</param>
public sealed record PlanTerms(Plan Plan, long StorageBytes, long ItemBytes, IReadOnlyList<PlanPrice> Prices)
{
    /// <summary>The plan's price for <paramref name="period" />.</summary>
    public PlanPrice Price(BillingPeriod period) => Prices.Single(price => price.Period == period);
}

/// <summary>
///     The hosted server's plans (System Requirements Document §4.9.1, BR-62): the one place the server holds their
///     storage, item size and displayed prices. Paddle's catalog holds the prices actually charged; the server maps
///     Paddle's price identifiers to plans through its configuration (<c>MOSAIC_PADDLE_PRICE_&lt;PLAN&gt;_&lt;PERIOD&gt;</c>),
///     never through these figures.
/// </summary>
/// <remarks>Sizes count in powers of 1024, as the apps show them: 1 GB is 1024³ bytes, 50 MB is 50 × 1024² bytes.</remarks>
public static class PlanCatalog
{
    private const long MegaByte = 1024L * 1024;
    private const long GigaByte = 1024L * MegaByte;

    /// <summary>Every plan, smallest first.</summary>
    public static IReadOnlyList<PlanTerms> All { get; } =
    [
        Terms(Plan.Sync, 1 * GigaByte, 50 * MegaByte, usdCents: 400, brlCents: 1990),
        Terms(Plan.SyncPlus, 10 * GigaByte, 200 * MegaByte, usdCents: 800, brlCents: 3990),
        Terms(Plan.SyncPro, 100 * GigaByte, 200 * MegaByte, usdCents: 1500, brlCents: 7490)
    ];

    /// <summary>The terms of <paramref name="plan" />.</summary>
    public static PlanTerms Of(Plan plan) => All.Single(terms => terms.Plan == plan);

    // A year costs ten months (BR-62).
    private static PlanTerms Terms(Plan plan, long storageBytes, long itemBytes, long usdCents, long brlCents) =>
        new(plan, storageBytes, itemBytes,
        [
            new PlanPrice(BillingPeriod.Monthly, usdCents, brlCents),
            new PlanPrice(BillingPeriod.Yearly, usdCents * 10, brlCents * 10)
        ]);
}
