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

    /// <summary>
    ///     The version of the vault key it holds: 1 for the vault's first key, one more at each key replacement (UC-59 step
    ///     2, FR-VK-20). Both envelopes of an account hold the same one; a device that holds an older vault key reads the
    ///     new one sealed to it.
    /// </summary>
    public int VaultKeyVersion { get; set; } = 1;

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

    /// <summary>
    ///     Whether this envelope still holds <paramref name="wrappedKey" />, byte for byte: the one a device read before it
    ///     replaces it (UC-12). Every wrapping has a random nonce, so two envelopes never hold the same bytes.
    /// </summary>
    public bool Holds(byte[] wrappedKey) =>
        wrappedKey is { Length: > 0 } && WrappedKey.AsSpan().SequenceEqual(wrappedKey);

    /// <summary>
    ///     Replaces the wrapped key, its salt and its limits with <paramref name="key" /> (UC-12 step 4, FR-VK-11), for the
    ///     same account and kind.
    /// </summary>
    /// <exception cref="ArgumentException">
    ///     A part of <paramref name="key" /> is outside the bounds the server keeps; nothing changes.
    /// </exception>
    public void Replace(WrappedVaultKey key, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (!key.IsWithinBounds)
        {
            throw new ArgumentException("The envelope is not one the server keeps.", nameof(key));
        }

        WrappedKey = key.WrappedKey;
        Salt = key.Salt;
        OpsLimit = key.OpsLimit;
        MemLimit = key.MemLimit;
        UpdatedAt = now;
    }

    /// <summary>
    ///     Replaces the envelope with <paramref name="key" />, which wraps the vault key of version
    ///     <paramref name="vaultKeyVersion" /> (UC-59 step 2, FR-VK-20): a new vault key, wrapped with a fresh salt.
    /// </summary>
    /// <exception cref="ArgumentException">
    ///     A part of <paramref name="key" /> is outside the bounds the server keeps; nothing changes.
    /// </exception>
    public void ReplaceVaultKey(WrappedVaultKey key, int vaultKeyVersion, DateTimeOffset now)
    {
        Replace(key, now);
        VaultKeyVersion = vaultKeyVersion;
    }
}
