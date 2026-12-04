using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class DeviceSessionDbMap
{
    public static void Configure(this EntityTypeBuilder<DeviceSession> session)
    {
        session.ToTable("device_session");

        session.HasKey(x => x.Id);

        // One session per device (§4.6).
        session.HasIndex(x => x.DeviceId).IsUnique();

        // A renewal finds its session by the token's hash (UC-05); two tokens never share one.
        session.Property(x => x.RenewalTokenHash).IsRequired();
        session.HasIndex(x => x.RenewalTokenHash).IsUnique();

        session.Property(x => x.RenewalExpiresAt).IsRequired();
    }
}
