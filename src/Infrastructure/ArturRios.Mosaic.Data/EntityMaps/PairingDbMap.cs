using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Pairings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class PairingDbMap
{
    /// <summary>The longest of the enums' names, stored as text so the rows read as the specification does.</summary>
    private const int EnumLength = 16;

    /// <summary>The index that keeps a code to one pairing in use, so a typed code names one pairing only.</summary>
    public const string CodeInUseIndex = "ix_pairing_code_hash_in_use";

    public static void Configure(this EntityTypeBuilder<Pairing> pairing)
    {
        pairing.ToTable("pairing");

        pairing.HasKey(x => x.Id);

        pairing.Property(x => x.PublicId).IsRequired();
        pairing.HasIndex(x => x.PublicId).IsUnique();

        pairing.Property(x => x.SecretHash).IsRequired();
        pairing.Property(x => x.CodeHash).IsRequired();

        // A typed code finds its pairing among the ones in use (UC-11 step 3); a finished pairing's code may come again.
        pairing.HasIndex(x => x.CodeHash, CodeInUseIndex)
            .HasDatabaseName(CodeInUseIndex)
            .IsUnique()
            .HasFilter("status IN ('Open', 'Requested', 'Approved')");

        pairing.HasIndex(x => x.ClaimTokenHash).IsUnique();

        pairing.Property(x => x.DeviceKind).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        pairing.Property(x => x.RequesterDeviceName).HasMaxLength(DeviceRegistration.MaximumNameLength);
        pairing.Property(x => x.RequesterPlatform).HasConversion<string>().HasMaxLength(EnumLength);
        pairing.Property(x => x.RequesterClient).HasConversion<string>().HasMaxLength(EnumLength);

        // The status is the row's concurrency token: of two devices requesting, or claiming, the same pairing at once,
        // one wins and the other is refused (UC-11 AF-04), and a decline never undoes an approval written meanwhile.
        pairing.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(EnumLength)
            .IsConcurrencyToken();

        pairing.Property(x => x.ExpiresAt).IsRequired();

        // The device that opened it: removing that device closes its pairings with it.
        pairing.HasOne(x => x.CreatorDevice)
            .WithMany()
            .HasForeignKey(x => x.CreatorDeviceId)
            .OnDelete(DeleteBehavior.Cascade);

        pairing.HasMany(x => x.Keys)
            .WithOne(x => x.Pairing)
            .HasForeignKey(x => x.PairingId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    public static void Configure(this EntityTypeBuilder<PairingKey> key)
    {
        key.ToTable("pairing_key");

        key.HasKey(x => x.Id);

        key.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        key.Property(x => x.SealedKey).HasMaxLength(SealedKey.MaximumLength);

        key.HasIndex(x => new { x.PairingId, x.ContentKeyId }).IsUnique();

        // A project's key retired by a replacement (UC-59) leaves the pairings that named it.
        key.HasOne(x => x.ContentKey)
            .WithMany()
            .HasForeignKey(x => x.ContentKeyId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
