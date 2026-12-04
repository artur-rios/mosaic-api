using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Vault;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class ContentKeyDbMap
{
    public static void Configure(this EntityTypeBuilder<ContentKey> key)
    {
        key.ToTable("content_key");

        key.HasKey(x => x.Id);

        // Made on the devices, so unique only within the account (§4.4): another account's key may share it.
        key.Property(x => x.PublicId).IsRequired();
        key.HasIndex(x => new { x.AccountId, x.PublicId }).IsUnique();

        key.Property(x => x.WrappedKey).IsRequired().HasMaxLength(WrappedContentKey.MaximumWrappedKeyLength);
    }
}
