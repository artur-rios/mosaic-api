using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class DeviceDbMap
{
    /// <summary>The longest of the enums' names, stored as text so the rows read as the specification does.</summary>
    private const int EnumLength = 16;

    public static void Configure(this EntityTypeBuilder<Device> device)
    {
        device.ToTable("device");

        device.HasKey(x => x.Id);

        device.Property(x => x.PublicId).IsRequired();
        device.HasIndex(x => x.PublicId).IsUnique();

        device.Property(x => x.Name).IsRequired().HasMaxLength(DeviceRegistration.MaximumNameLength);
        device.Property(x => x.Platform).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        device.Property(x => x.Client).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        device.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        device.Property(x => x.EncryptionPublicKey).IsRequired();
        device.Property(x => x.SigningPublicKey).IsRequired();
        device.Property(x => x.SignedInAt).IsRequired();
        device.Property(x => x.LastActiveAt).IsRequired();

        device.HasOne(x => x.Session)
            .WithOne(x => x.Device)
            .HasForeignKey<DeviceSession>(x => x.DeviceId)
            .OnDelete(DeleteBehavior.Cascade);

        // The keys sealed to it go with it (§4.4).
        device.HasMany(x => x.KeyGrants)
            .WithOne(x => x.Device)
            .HasForeignKey(x => x.DeviceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
