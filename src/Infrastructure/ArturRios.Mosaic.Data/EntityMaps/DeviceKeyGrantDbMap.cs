using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Pairings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class DeviceKeyGrantDbMap
{
    /// <summary>The longest of the kinds' names, stored as text so the rows read as the specification does.</summary>
    private const int EnumLength = 16;

    /// <summary>The index that keeps a device to one sealed vault key.</summary>
    public const string OneVaultKeyIndex = "ix_device_key_grant_device_id_vault_key";

    public static void Configure(this EntityTypeBuilder<DeviceKeyGrant> grant)
    {
        grant.ToTable("device_key_grant");

        grant.HasKey(x => x.Id);

        grant.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        grant.Property(x => x.SealedKey).IsRequired().HasMaxLength(SealedKey.MaximumLength);

        // A content key is sealed to a device once (§4.4); so is the vault key.
        grant.HasIndex(x => new { x.DeviceId, x.ContentKeyId }).IsUnique();
        grant.HasIndex(x => x.DeviceId, OneVaultKeyIndex)
            .HasDatabaseName(OneVaultKeyIndex)
            .IsUnique()
            .HasFilter("kind = 'VaultKey'");

        // A retired content key (UC-59) is deleted, and the grants of it with it.
        grant.HasOne(x => x.ContentKey)
            .WithMany()
            .HasForeignKey(x => x.ContentKeyId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
