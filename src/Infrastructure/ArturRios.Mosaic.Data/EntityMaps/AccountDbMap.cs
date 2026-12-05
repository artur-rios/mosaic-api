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

        // A copy of the identity's name and email (UC-07), refreshed at each sign-in; none until the first one reads it.
        account.Property(x => x.Name).HasMaxLength(Account.MaximumNameLength);
        account.Property(x => x.Email).HasMaxLength(Account.MaximumEmailLength);

        account.Property(x => x.NextRevision).IsRequired();
        account.Property(x => x.StoredBytes).IsRequired();
        account.Property(x => x.CreatedAt).IsRequired();

        account.HasMany(x => x.Devices)
            .WithOne(x => x.Account)
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        // The vault's keys belong to the account: closing it deletes them with it (UC-08, FR-AC-15).
        account.HasMany(x => x.VaultEnvelopes)
            .WithOne(x => x.Account)
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        account.HasMany(x => x.ContentKeys)
            .WithOne(x => x.Account)
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        // Its pairings, and the sealed keys they carry, go with it too (FR-AC-15).
        account.HasMany(x => x.Pairings)
            .WithOne(x => x.Account)
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        // The keys its removed devices held that are due to be replaced (UC-14): only which keys, never a key.
        account.HasMany(x => x.PendingKeyReplacements)
            .WithOne(x => x.Account)
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
