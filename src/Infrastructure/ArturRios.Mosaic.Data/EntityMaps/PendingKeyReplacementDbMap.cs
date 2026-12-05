using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class PendingKeyReplacementDbMap
{
    /// <summary>The index that keeps an account to one record of its vault key being due.</summary>
    public const string OneVaultKeyIndex = "ix_pending_key_replacement_account_id_vault_key";

    public static void Configure(this EntityTypeBuilder<PendingKeyReplacement> due)
    {
        due.ToTable("pending_key_replacement");

        due.HasKey(x => x.Id);

        due.Property(x => x.DueSince).IsRequired();
        due.Ignore(x => x.IsVaultKey);

        // Replacing the key (UC-59) retires it; deleting it, or closing the account, takes the record with it.
        due.HasOne(x => x.ContentKey)
            .WithMany()
            .HasForeignKey(x => x.ContentKeyId)
            .OnDelete(DeleteBehavior.Cascade);

        // A key is due once, whichever devices held it: of two removals recording it at once, the second fails here
        // and reads the first's record again (UC-14).
        due.HasIndex(x => new { x.AccountId, x.ContentKeyId }).IsUnique();
        due.HasIndex(x => x.AccountId, OneVaultKeyIndex)
            .HasDatabaseName(OneVaultKeyIndex)
            .IsUnique()
            .HasFilter("content_key_id IS NULL");
    }
}
