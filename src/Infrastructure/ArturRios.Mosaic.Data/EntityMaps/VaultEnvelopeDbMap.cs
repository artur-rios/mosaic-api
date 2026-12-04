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

        envelope.Property(x => x.WrappedKey).IsRequired().HasMaxLength(WrappedVaultKey.MaximumWrappedKeyLength);
        envelope.Property(x => x.Salt).IsRequired().HasMaxLength(WrappedVaultKey.MaximumSaltLength);
        envelope.Property(x => x.OpsLimit).IsRequired();
        envelope.Property(x => x.MemLimit).IsRequired();
        envelope.Property(x => x.UpdatedAt).IsRequired();
    }
}
