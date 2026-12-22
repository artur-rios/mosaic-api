using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class ItemDbMap
{
    /// <summary>The index that keeps an account's revision numbers unique, and serves its change feed in their order.</summary>
    public const string RevisionIndex = "ix_item_account_id_current_revision";

    /// <summary>The index of the items in the Trash, in key order, which the daily purge walks (UC-53).</summary>
    public const string TrashIndex = "ix_item_in_trash";

    public static void Configure(this EntityTypeBuilder<Item> item)
    {
        item.ToTable("item");

        item.HasKey(x => x.Id);

        // Made on the devices, so unique only within the account (§4.0): of two devices creating the same item at once,
        // the second fails here and is answered with the first's revision (UC-15 AF-01).
        item.Property(x => x.PublicId).IsRequired();
        item.HasIndex(x => new { x.AccountId, x.PublicId }).IsUnique();

        item.Property(x => x.CurrentRevision).IsRequired();
        item.HasIndex(x => new { x.AccountId, x.CurrentRevision }, RevisionIndex)
            .HasDatabaseName(RevisionIndex)
            .IsUnique();

        item.Property(x => x.Size).IsRequired();
        item.Property(x => x.UpdatedAt).IsRequired();

        // The daily purge (UC-53) pages through the items in the Trash since before its bound, in key order: only the
        // items in the Trash are indexed, so a run reads those, never the whole table, and the index stays small.
        item.HasIndex(x => x.Id, TrashIndex)
            .HasDatabaseName(TrashIndex)
            .HasFilter("trashed_at IS NOT NULL");

        // A tombstone (UC-52): the item deleted permanently keeps its row, without a revision, so the change feed lists its
        // deletion at its own number, and its identifier is never stored again.
        item.Property(x => x.DeletedAt);

        // A content key encrypting an item is not deleted but with its account: a key replacement re-encrypts the items
        // first and only retires the key (UC-59). An item whose key were gone could not be read by anyone, so it goes
        // with it, and no key into an account's tables blocks its closure.
        item.HasOne(x => x.ContentKey)
            .WithMany()
            .HasForeignKey(x => x.ContentKeyId)
            .OnDelete(DeleteBehavior.Cascade);

        item.HasOne(x => x.Revision)
            .WithOne(x => x.Item)
            .HasForeignKey<Revision>(x => x.ItemId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
