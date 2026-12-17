using ArturRios.Data.Relational.Core.Entities;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     An event of the payment provider's that the server applied, or skipped as older, to a subscription it holds
///     (System Requirements Document §4.9): recorded once per <see cref="EventId" />, so an event the provider delivers
///     again is answered without being taken up again (FR-BL-04, NFR-22).
/// </summary>
/// <remarks>
///     Only the provider's identifier, type and time are kept, never the event's body (NFR-10). Events of no subscription
///     the server holds, such as another app's of the same seller, are not recorded.
/// </remarks>
public class BillingEvent : Entity<long>
{
    /// <summary>The provider's identifier of the event. Unique.</summary>
    public string EventId { get; set; } = string.Empty;

    /// <summary>The provider's event type, such as <c>subscription.created</c>.</summary>
    public string EventType { get; set; } = string.Empty;

    /// <summary>When the event occurred at the provider: the order events are applied in.</summary>
    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>When the server recorded the event.</summary>
    public DateTimeOffset ProcessedAt { get; set; }
}
