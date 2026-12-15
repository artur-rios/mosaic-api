using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Shared.Billing;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     An account's subscription, its scheduled change and its limits (System Requirements Document §5.7), as the app shows
///     them: what <c>SubscriptionChanged</c> announces, and what the app reads to show a checkout's subscription as
///     pending until Paddle's notification arrives (UC-72 AF-03).
/// </summary>
public class SubscriptionQueryOutput : QueryOutput
{
    /// <summary>Whether the server takes payments; without them there are no subscriptions, and the limits are configured.</summary>
    public bool PaymentsEnabled { get; init; }

    /// <summary>The subscription; <see langword="null" /> while the account has none.</summary>
    public SubscriptionView? Subscription { get; init; }

    /// <summary>When the first payment was made, from which the 14-day refund window counts (BR-68).</summary>
    public DateTimeOffset? FirstPaidAt { get; init; }

    /// <summary>
    ///     When the server deletes the vault, while the subscription has ended (FR-BL-10): the date the daily job set, or
    ///     the one it will set for a subscription past its end.
    /// </summary>
    public DateTimeOffset? VaultDeletesAt { get; init; }

    /// <summary>When the server deleted the vault after the subscription ended (UC-76 step 3); until a device uploads it again.</summary>
    public DateTimeOffset? VaultDeletedAt { get; init; }

    /// <summary>The account's stored bytes against the limits its uploads are held to.</summary>
    public SubscriptionLimitsOutput Limits { get; init; } = new();
}

/// <summary>The account's stored bytes, quota and item limit; a limit is <see langword="null" /> when there is none.</summary>
public class SubscriptionLimitsOutput
{
    public long StoredBytes { get; init; }

    public long? QuotaBytes { get; init; }

    public long? ItemBytes { get; init; }
}
