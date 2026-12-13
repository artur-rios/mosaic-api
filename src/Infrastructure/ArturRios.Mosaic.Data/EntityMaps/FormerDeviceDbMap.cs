using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class FormerDeviceDbMap
{
    /// <summary>The longest of the kinds' names, stored as text so the rows read as the specification does.</summary>
    private const int EnumLength = 16;

    public static void Configure(this EntityTypeBuilder<FormerDevice> device)
    {
        device.ToTable("former_device");

        device.HasKey(x => x.Id);

        // A device of the previous remote is carried once (UC-55 step 2).
        device.Property(x => x.PublicId).IsRequired();
        device.HasIndex(x => new { x.AccountId, x.PublicId }).IsUnique();

        device.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);
        device.Property(x => x.Name).HasMaxLength(DeviceRegistration.MaximumNameLength);
        device.Property(x => x.SigningPublicKey).IsRequired().HasMaxLength(DeviceRegistration.PublicKeyLength);
    }
}
