using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Vault;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ArturRios.Mosaic.Data.EntityMaps;

internal static class VaultEnvelopeDbMap
{
    /// <summary>The longest of the kinds' names, stored as text so the rows read as the specification does.</summary>
    private const int EnumLength = 16;

    public static void Configure(this EntityTypeBuilder<VaultEnvelope> envelope)
    {
        envelope.ToTable("vault_envelope");

        envelope.HasKey(x => x.Id);

        envelope.Property(x => x.Kind).IsRequired().HasConversion<string>().HasMaxLength(EnumLength);

        // One envelope of each kind per account (§4.3): of two devices creating the same account's vault at once, the
        // second one's insert fails here, and its whole creation with it (UC-09 AF-03, FR-VK-03).
        envelope.HasIndex(x => new { x.AccountId, x.Kind }).IsUnique();

        // A passphrase change replaces the envelope only while it still holds the wrapped key the device read (UC-12): of
        // two changes saved at once, the second one's update finds no such row and fails, and is answered as a conflict.
        envelope.Property(x => x.WrappedKey).IsRequired().HasMaxLength(WrappedVaultKey.MaximumWrappedKeyLength)
            .IsConcurrencyToken();
        envelope.Property(x => x.Salt).IsRequired().HasMaxLength(WrappedVaultKey.MaximumSaltLength);
        envelope.Property(x => x.OpsLimit).IsRequired();
        envelope.Property(x => x.MemLimit).IsRequired();
        envelope.Property(x => x.UpdatedAt).IsRequired();

        // The vault key's version (UC-59): 1 until a key replacement stores a new vault key.
        envelope.Property(x => x.VaultKeyVersion).IsRequired();
    }
}
