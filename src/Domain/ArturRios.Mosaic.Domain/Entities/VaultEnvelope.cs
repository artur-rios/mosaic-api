using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     One of an account's two vault envelopes (System Requirements Document §4.3, FR-VK-03): the vault key wrapped by a
///     key derived from the passphrase or from the recovery key, with the derivation's salt and limits. An account has
///     both or neither; the server never holds a key it can read (FR-VK-14).
/// </summary>
/// <remarks>Its bytes are never logged (NFR-10).</remarks>
public class VaultEnvelope : Entity<long>
{
    public long AccountId { get; set; }

    public Account Account { get; set; } = null!;

    /// <summary>Which secret wraps the key; one envelope of each kind per account.</summary>
    public VaultEnvelopeKind Kind { get; set; }

    /// <summary>The vault key, encrypted on the device.</summary>
    public byte[] WrappedKey { get; set; } = [];

    /// <summary>The Argon2id salt, fresh on every replacement.</summary>
    public byte[] Salt { get; set; } = [];

    public int OpsLimit { get; set; }

    public long MemLimit { get; set; }

    /// <summary>When the envelope was stored or last replaced.</summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The <paramref name="kind" /> envelope of the account <paramref name="accountId" />, holding <paramref name="key" />.</summary>
    /// <exception cref="ArgumentException">A part of <paramref name="key" /> is outside the bounds the server keeps.</exception>
    public static VaultEnvelope Of(long accountId, VaultEnvelopeKind kind, WrappedVaultKey key, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (!key.IsWithinBounds)
        {
            throw new ArgumentException("The envelope is not one the server keeps.", nameof(key));
        }

        return new VaultEnvelope
        {
            AccountId = accountId,
            Kind = kind,
            WrappedKey = key.WrappedKey,
            Salt = key.Salt,
            OpsLimit = key.OpsLimit,
            MemLimit = key.MemLimit,
            UpdatedAt = now
        };
    }
}
