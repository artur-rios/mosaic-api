using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class KeyReplacementClaimDbMap
{
    public static void Configure(this EntityTypeBuilder<KeyReplacementClaim> claim)
    {
        claim.ToTable("key_replacement_claim");

        claim.HasKey(x => x.Id);

        // One claim per account (UC-59): of two devices claiming the first one at once, the second's insert fails here.
        claim.HasIndex(x => x.AccountId).IsUnique();

        // Every claim, renewal and takeover moves the expiry: of two devices taking an expired claim at once, the second's
        // update finds the row changed and fails, and reads the first's claim.
        claim.Property(x => x.ExpiresAt).IsRequired().IsConcurrencyToken();

        claim.HasOne(x => x.Device)
            .WithMany()
            .HasForeignKey(x => x.DeviceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
