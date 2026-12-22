using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class SubscriptionDbMap
{
    /// <summary>The longest of the enums' names, stored as text so the rows read as the specification does.</summary>
    private const int EnumLength = 16;

    /// <summary>The payment provider's identifiers are UUIDs; anything much longer is not one of them.</summary>
    private const int ProviderIdLength = 64;

    public static void Configure(this EntityTypeBuilder<Subscription> subscription)
    {
        subscription.ToTable("subscription");

        subscription.HasKey(x => x.Id);

        // At most one per account (§4.9): of two events creating it at once, the second fails here and is sent again by
        // the provider, then applied over the first.
        subscription.HasIndex(x => x.AccountId).IsUnique();

        // A provider's subscription belongs to one account; an event without a verified reference finds it by this.
        subscription.Property(x => x.ProviderSubscriptionId).HasMaxLength(ProviderIdLength);
        subscription.HasIndex(x => x.ProviderSubscriptionId).IsUnique();
        subscription.Property(x => x.ProviderCustomerId).HasMaxLength(ProviderIdLength);

        subscription.Property(x => x.Source).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        subscription.Property(x => x.Plan).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        subscription.Property(x => x.Period).HasConversion<string>().HasMaxLength(EnumLength);
        subscription.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        subscription.Property(x => x.ScheduledPlan).HasConversion<string>().HasMaxLength(EnumLength);
        subscription.Property(x => x.ScheduledPeriod).HasConversion<string>().HasMaxLength(EnumLength);

        // Every change sets it: as a concurrency token it makes two events applied at once save one after the other,
        // the second failing and sent again by the provider over the first's state (UC-75 AF-03).
        subscription.Property(x => x.UpdatedAt).IsRequired().IsConcurrencyToken();
    }
}
