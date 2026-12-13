using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Moving;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class VaultMoveDbMap
{
    /// <summary>The longest of the kinds' names, stored as text so the rows read as the specification does.</summary>
    private const int EnumLength = 16;

    public static void Configure(this EntityTypeBuilder<VaultMove> move)
    {
        move.ToTable("vault_move");

        move.HasKey(x => x.Id);

        // One move per account (UC-55 step 4): of two devices recording one at once, the second's insert fails here and
        // reads the first's record.
        move.HasIndex(x => x.AccountId).IsUnique();

        move.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        move.Property(x => x.Address).HasMaxLength(VaultMoveTarget.MaximumAddressLength);
        move.Property(x => x.MovedAt).IsRequired();
        move.Ignore(x => x.Target);

        // The device that moved it; a device's row stays while its account does.
        move.HasOne(x => x.Device)
            .WithMany()
            .HasForeignKey(x => x.DeviceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
