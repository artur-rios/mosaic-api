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
        account.Property(x => x.EmailVerified).IsRequired().HasDefaultValue(false);

        // Every upload takes the next number and changes it (UC-15): as a concurrency token it makes two uploads of one
        // account save one after the other, so revisions are saved in their numbers' order and the change feed, read
        // from a number, never skips one saved later with a smaller number.
        account.Property(x => x.NextRevision).IsRequired().IsConcurrencyToken();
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

        // Its items and their revisions (UC-15) go with it at once (FR-AC-15); their contents are erased after.
        account.HasMany(x => x.Items)
            .WithOne(x => x.Account)
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        // The devices of the vault's previous remote (UC-55) and the record of its move away from here go with it too.
        account.HasMany(x => x.FormerDevices)
            .WithOne(x => x.Account)
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        // The key replacement under way (UC-59), one per account, goes with it too.
        account.HasOne(x => x.KeyReplacementClaim)
            .WithOne(x => x.Account)
            .HasForeignKey<KeyReplacementClaim>(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        account.HasOne(x => x.VaultMove)
            .WithOne(x => x.Account)
            .HasForeignKey<VaultMove>(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        // Its subscription, one per account, goes with it too (UC-08); the provider is told to cancel it first.
        account.HasOne(x => x.Subscription)
            .WithOne(x => x.Account)
            .HasForeignKey<Subscription>(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
