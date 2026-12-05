using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class RevisionDbMap
{
    /// <summary>The longest storage key: IContentStorage's own bound.</summary>
    private const int StorageKeyLength = 255;

    public static void Configure(this EntityTypeBuilder<Revision> revision)
    {
        revision.ToTable("revision");

        revision.HasKey(x => x.Id);

        // Only the current revision of an item is kept (FR-SY-12).
        revision.HasIndex(x => x.ItemId).IsUnique();

        revision.Property(x => x.Number).IsRequired();
        revision.Property(x => x.StorageKey).IsRequired().HasMaxLength(StorageKeyLength);
        revision.Property(x => x.Signature).IsRequired().HasMaxLength(NewRevision.SignatureLength);
        revision.Property(x => x.CreatedAt).IsRequired();

        // A device's row stays when it is removed (UC-14) and goes only with its account, which takes the revisions
        // too. Cascading, rather than restricting, keeps every key into an account's tables from blocking its closure.
        revision.HasOne(x => x.Device)
            .WithMany()
            .HasForeignKey(x => x.DeviceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
