using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class AccountDbMap
{
    public static void Configure(this EntityTypeBuilder<Account> account)
    {
        account.ToTable("account");

        account.HasKey(x => x.Id);

        account.Property(x => x.PublicId).IsRequired();
        account.HasIndex(x => x.PublicId).IsUnique();

        // One account per Heimdall identity (FR-AC-08): two first sign-ins racing each other make one account.
        account.Property(x => x.HeimdallIdentityId).IsRequired();
        account.HasIndex(x => x.HeimdallIdentityId).IsUnique();

        account.Property(x => x.NextRevision).IsRequired();
        account.Property(x => x.StoredBytes).IsRequired();
        account.Property(x => x.CreatedAt).IsRequired();

        account.HasMany(x => x.Devices)
            .WithOne(x => x.Account)
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
