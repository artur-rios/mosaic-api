using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class SubscriptionDbMap
{
    /// <summary>The longest of the enums' names, stored as text so the rows read as the specification does.</summary>
    private const int EnumLength = 16;

    /// <summary>Paddle's identifiers are a prefix and 26 characters; anything much longer is not one of them.</summary>
    private const int PaddleIdLength = 64;

    public static void Configure(this EntityTypeBuilder<Subscription> subscription)
    {
        subscription.ToTable("subscription");

        subscription.HasKey(x => x.Id);

        // At most one per account (§4.9): of two notifications creating it at once, the second fails here and is retried
        // by Paddle, then applied over the first.
        subscription.HasIndex(x => x.AccountId).IsUnique();

        // A Paddle subscription belongs to one account; a refund, which names no account, finds it by this.
        subscription.Property(x => x.PaddleSubscriptionId).HasMaxLength(PaddleIdLength);
        subscription.HasIndex(x => x.PaddleSubscriptionId).IsUnique();
        subscription.Property(x => x.PaddleCustomerId).HasMaxLength(PaddleIdLength);
        subscription.Property(x => x.FirstTransactionId).HasMaxLength(PaddleIdLength);

        subscription.Property(x => x.Source).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        subscription.Property(x => x.Plan).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        subscription.Property(x => x.Period).HasConversion<string>().HasMaxLength(EnumLength);
        subscription.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        subscription.Property(x => x.ScheduledPlan).HasConversion<string>().HasMaxLength(EnumLength);
        subscription.Property(x => x.ScheduledPeriod).HasConversion<string>().HasMaxLength(EnumLength);
        subscription.Property(x => x.PaysWithPix).IsRequired();
        subscription.Property(x => x.PaddleCancelPending).IsRequired();

        // The subscriptions whose cancellation Paddle has yet to confirm, which the daily job retries.
        subscription.HasIndex(x => x.PaddleCancelPending).HasFilter("paddle_cancel_pending");

        // Every change sets it: as a concurrency token it makes two notifications applied at once save one after the
        // other, the second failing and retried by Paddle over the first's state (UC-75 AF-03).
        subscription.Property(x => x.UpdatedAt).IsRequired().IsConcurrencyToken();
    }
}
