using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Shared.Billing;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     What this server offers (UC-71, FR-BL-01, FR-BL-14): whether it takes payments, the plans when it does, and its
///     own limits when it does not. The same for every caller, so anyone may read it (System Requirements Document §7).
/// </summary>
public class ServerQueryOutput : QueryOutput
{
    /// <summary>Whether the server takes payments: the hosted service. A self-hosted server does not (BR-69).</summary>
    public bool PaymentsEnabled { get; init; }

    /// <summary>The plans, smallest first, with payments; empty without, since a server without payments has none.</summary>
    public IReadOnlyList<ServerPlanOutput> Plans { get; init; } = [];

    /// <summary>
    ///     Without payments, the limits every account is held to (<c>MOSAIC_QUOTA_ACCOUNT_BYTES</c>,
    ///     <c>MOSAIC_QUOTA_ITEM_BYTES</c>); <see langword="null" /> with payments, where each plan sets them.
    /// </summary>
    public ServerLimitsOutput? Limits { get; init; }

}

/// <summary>A plan as the app shows it before checkout (System Requirements Document §4.9.1).</summary>
public class ServerPlanOutput
{
    /// <summary><c>Sync</c>, <c>SyncPlus</c> or <c>SyncPro</c>: the identifier a checkout (UC-72) names.</summary>
    public string Plan { get; init; } = string.Empty;

    /// <summary>The most an account on the plan may store, in bytes (powers of 1024).</summary>
    public long StorageBytes { get; init; }

    /// <summary>The largest item an account on the plan may upload, in bytes (powers of 1024).</summary>
    public long ItemBytes { get; init; }

    /// <summary>
    ///     The monthly price, then the yearly one, as the payment provider's catalogue lists them (BR-62); empty while the
    ///     provider's prices could not be read yet.
    /// </summary>
    public IReadOnlyList<PlanPriceOutput> Prices { get; init; } = [];
}

/// <summary>A plan's price for one period, in every currency the provider sells it in.</summary>
public class PlanPriceOutput
{
    /// <summary><c>Monthly</c> or <c>Yearly</c>: the period a checkout (UC-72) names.</summary>
    public string Period { get; init; } = string.Empty;

    /// <summary>Its amounts, one per currency, such as <c>BRL</c> and <c>USD</c>.</summary>
    public IReadOnlyList<PriceAmountOutput> Amounts { get; init; } = [];

    /// <summary>The output of <paramref name="price" />.</summary>
    public static PlanPriceOutput Of(PlanPrice price) => new()
    {
        Period = price.Choice.Period.ToString(),
        Amounts =
        [
            .. price.Amounts.Select(amount => new PriceAmountOutput
            {
                Currency = amount.Currency,
                Amount = amount.Amount
            })
        ]
    };
}

/// <summary>An amount of a price: what the provider charges, its taxes as it applies them.</summary>
public class PriceAmountOutput
{
    /// <summary>The ISO 4217 code, such as <c>BRL</c> or <c>USD</c>.</summary>
    public string Currency { get; init; } = string.Empty;

    /// <summary>The amount in the currency's minor unit: cents, centavos.</summary>
    public long Amount { get; init; }
}

/// <summary>A server without payments' limits; <see langword="null" /> for no limit.</summary>
public class ServerLimitsOutput
{
    /// <summary>The most every account may store, in bytes; <see langword="null" /> for no limit.</summary>
    public long? QuotaBytes { get; init; }

    /// <summary>The largest item a device may upload, in bytes; <see langword="null" /> for no limit.</summary>
    public long? ItemBytes { get; init; }
}
