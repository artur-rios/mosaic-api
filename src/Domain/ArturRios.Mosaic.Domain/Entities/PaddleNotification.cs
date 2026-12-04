using ArturRios.Data.Relational.Core.Entities;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     A notification Paddle sent and the server accepted (System Requirements Document §4.9): recorded once
///     per <see cref="NotificationId" />, so a notification Paddle repeats is answered without being taken up
///     again (FR-BL-04, NFR-22).
/// </summary>
/// <remarks>
///     Only Paddle's identifiers and times are kept, never the notification's body (NFR-10).
/// </remarks>
public class PaddleNotification : Entity<long>
{
    /// <summary>Paddle's identifier of the notification (<c>notification_id</c>, <c>ntf_…</c>). Unique.</summary>
    public string NotificationId { get; set; } = string.Empty;

    /// <summary>Paddle's event type, such as <c>subscription.created</c>.</summary>
    public string EventType { get; set; } = string.Empty;

    /// <summary>When the event occurred at Paddle (<c>occurred_at</c>): the order notifications are applied in.</summary>
    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>When the server recorded the notification.</summary>
    public DateTimeOffset ProcessedAt { get; set; }
}
