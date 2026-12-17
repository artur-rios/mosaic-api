using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class BillingEventDbMap
{
    public static void Configure(this EntityTypeBuilder<BillingEvent> billingEvent)
    {
        billingEvent.ToTable("billing_event");

        billingEvent.HasKey(x => x.Id);

        // Each event is recorded once (FR-BL-04, NFR-22): the unique index is what makes a repeat, even two deliveries
        // racing each other, a no-op rather than a second record.
        billingEvent.Property(x => x.EventId).IsRequired();
        billingEvent.HasIndex(x => x.EventId).IsUnique();

        billingEvent.Property(x => x.EventType).IsRequired();
        billingEvent.Property(x => x.OccurredAt).IsRequired();
        billingEvent.Property(x => x.ProcessedAt).IsRequired();
    }
}
