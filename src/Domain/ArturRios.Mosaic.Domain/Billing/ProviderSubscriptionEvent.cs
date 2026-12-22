namespace ArturRios.Mosaic.Domain.Billing;

/// <summary>The provider's state of a subscription, as far as Mosaic tells them apart (UC-75).</summary>
public enum ProviderSubscriptionState
{
    /// <summary>Paid and running, or in a trial the provider's price carries.</summary>
    Active,

    /// <summary>A renewal failed and the provider is retrying it.</summary>
    PastDue,

    /// <summary>The provider stopped retrying and suspended it, unpaid.</summary>
    Unpaid,

    /// <summary>The provider ended it.</summary>
    Canceled,

    /// <summary>Any state Mosaic never sells, such as paused.</summary>
    Other
}

/// <summary>
///     What the server takes from one of the provider's subscription events to apply it (UC-75 step 3): the subscription
///     as the provider holds it after the event, and nothing else of the event's body. <see cref="OccurredAt" /> is the
///     order events are applied in (AF-03).
/// </summary>
/// <param name="OccurredAt">When the event occurred at the provider.</param>
/// <param name="SubscriptionId">The provider's identifier of the subscription.</param>
/// <param name="CustomerId">The provider's identifier of its customer, when it gave one.</param>
/// <param name="State">The subscription's state.</param>
/// <param name="Choice">The plan and period its price sells; <see langword="null" /> for a price the server does not know.</param>
/// <param name="PeriodEndsAt">The end of the current period, when the provider gave it.</param>
/// <param name="CancelsAtPeriodEnd">Whether it is set to be cancelled when its period ends.</param>
public sealed record ProviderSubscriptionEvent(
    DateTimeOffset OccurredAt,
    string SubscriptionId,
    string? CustomerId,
    ProviderSubscriptionState State,
    PlanChoice? Choice,
    DateTimeOffset? PeriodEndsAt,
    bool CancelsAtPeriodEnd);
