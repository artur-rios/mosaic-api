using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class PaddleNotificationDbMap
{
    public static void Configure(this EntityTypeBuilder<PaddleNotification> notification)
    {
        notification.ToTable("paddle_notification");

        notification.HasKey(x => x.Id);

        // Each notification is recorded once (FR-BL-04, NFR-22): the unique index is what makes a repeat,
        // even two deliveries racing each other, a no-op rather than a second record.
        notification.Property(x => x.NotificationId).IsRequired();
        notification.HasIndex(x => x.NotificationId).IsUnique();

        notification.Property(x => x.EventType).IsRequired();
        notification.Property(x => x.OccurredAt).IsRequired();
        notification.Property(x => x.ProcessedAt).IsRequired();
    }
}
