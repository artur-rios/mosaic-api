using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Vault;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class ContentKeyDbMap
{
    /// <summary>The longest of the kinds' names, stored as text so the rows read as the specification does.</summary>
    private const int EnumLength = 16;

    /// <summary>The index that keeps an account to one personal key that is not retired.</summary>
    public const string OnePersonalKeyIndex = "ix_content_key_account_id_personal";

    public static void Configure(this EntityTypeBuilder<ContentKey> key)
    {
        key.ToTable("content_key");

        key.HasKey(x => x.Id);

        // Made on the devices, so unique only within the account (§4.4): another account's key may share it.
        key.Property(x => x.PublicId).IsRequired();
        key.HasIndex(x => new { x.AccountId, x.PublicId }).IsUnique();

        key.Property(x => x.WrappedKey).IsRequired().HasMaxLength(WrappedContentKey.MaximumWrappedKeyLength);

        key.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);

        // One personal key per account, replaced and retired ones aside (UC-10, UC-59): of two writers storing one at
        // once, the second fails here, so a joining device never has to choose between two. A key replacement marks the
        // old personal key replaced before it stores its successor, in one transaction.
        key.HasIndex(x => x.AccountId, OnePersonalKeyIndex)
            .HasDatabaseName(OnePersonalKeyIndex)
            .IsUnique()
            .HasFilter("kind = 'Personal' AND retired_at IS NULL AND replaced_at IS NULL");

        // A key has one successor at most (UC-59 step 3): of two replacements storing one at once, the second fails here.
        // A retired key's row stays, so the successor keeps naming it; only closing the account deletes both.
        key.HasOne(x => x.Replaces)
            .WithMany()
            .HasForeignKey(x => x.ReplacesId)
            .OnDelete(DeleteBehavior.SetNull);
        key.HasIndex(x => x.ReplacesId).IsUnique().HasFilter("replaces_id IS NOT NULL");
        key.Ignore(x => x.IsLive);
        key.Ignore(x => x.IsCurrent);
    }
}
