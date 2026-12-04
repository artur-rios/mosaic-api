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

        // A renewal finds its session by the token's hash (UC-05); two tokens never share one. The hash is the row's
        // concurrency token: a renewal writes only where the hash is still the one it read, so of two renewals with
        // the same token one wins and the other is refused as the reuse it is (NFR-09).
        session.Property(x => x.RenewalTokenHash).IsRequired().IsConcurrencyToken();
        session.HasIndex(x => x.RenewalTokenHash).IsUnique();

        // A used token presented again is found by this one (AF-01).
        session.HasIndex(x => x.PreviousRenewalTokenHash).IsUnique();

        session.Property(x => x.RenewalExpiresAt).IsRequired();

        // The end is a concurrency token too: a write made from a copy read before the session ended (a renewal racing a
        // sign-out, UC-06) is refused rather than bringing the session back.
        session.Property(x => x.EndedAt).IsConcurrencyToken();
    }
}
