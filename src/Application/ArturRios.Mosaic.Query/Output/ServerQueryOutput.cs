using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     What this server offers (UC-71, FR-BL-01, FR-BL-14): whether it takes payments, the plans when it does, and its
///     own limits when it does not. The same for every caller, so anyone may read it (System Requirements Document §7).
/// </summary>
public class ServerQueryOutput : QueryOutput
{
    /// <summary>Whether the server takes payments: the hosted service. A self-hosted server does not (BR-69).</summary>
    public bool PaymentsEnabled { get; init; }

    /// <summary>The prices in US dollars are before tax, which Paddle adds where it is due (BR-62, §4.9.1).</summary>
    public bool UsdBeforeTax { get; init; } = true;

    /// <summary>The plans, smallest first, with payments; empty without, since a server without payments has none.</summary>
    public IReadOnlyList<ServerPlanOutput> Plans { get; init; } = [];

    /// <summary>
    ///     Without payments, the limits every account is held to (<c>MOSAIC_QUOTA_ACCOUNT_BYTES</c>,
    ///     <c>MOSAIC_QUOTA_ITEM_BYTES</c>); <see langword="null" /> with payments, where each plan sets them.
    /// </summary>
    public ServerLimitsOutput? Limits { get; init; }

    /// <summary>
    ///     With payments, what the web host's checkout page opens Paddle's checkout with (UC-72 step 2): Paddle's
    ///     environment and its client-side token, both public; <see langword="null" /> without.
    /// </summary>
    public ServerCheckoutOutput? Checkout { get; init; }
}

/// <summary>Paddle's environment and client-side token, which Paddle limits to opening checkouts and previewing prices.</summary>
public class ServerCheckoutOutput
{
    /// <summary><c>sandbox</c> or <c>production</c>.</summary>
    public string Environment { get; init; } = string.Empty;

    /// <summary>Paddle's client-side token (<c>test_…</c> or <c>live_…</c>).</summary>
    public string ClientToken { get; init; } = string.Empty;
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

    /// <summary>The monthly price, then the yearly one.</summary>
    public IReadOnlyList<ServerPlanPriceOutput> Prices { get; init; } = [];
}

/// <summary>A plan's price for one period.</summary>
public class ServerPlanPriceOutput
{
    /// <summary><c>Monthly</c> or <c>Yearly</c>: the period a checkout (UC-72) names.</summary>
    public string Period { get; init; } = string.Empty;

    /// <summary>In US cents, before tax.</summary>
    public long UsdCents { get; init; }

    /// <summary>In Brazilian centavos.</summary>
    public long BrlCents { get; init; }
}

/// <summary>A server without payments' limits; <see langword="null" /> for no limit.</summary>
public class ServerLimitsOutput
{
    /// <summary>The most every account may store, in bytes; <see langword="null" /> for no limit.</summary>
    public long? QuotaBytes { get; init; }

    /// <summary>The largest item a device may upload, in bytes; <see langword="null" /> for no limit.</summary>
    public long? ItemBytes { get; init; }
}
