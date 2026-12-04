namespace ArturRios.Mosaic.Domain.Vault;

/// <summary>
///     The vault key as an envelope holds it (System Requirements Document §4.3, FR-VK-02): encrypted on the device with a
///     key Argon2id derived from the passphrase or the recovery key, with that derivation's salt and limits, so any device
///     can derive the same key again (NFR-06). The server never sees the secret, the derived key or the vault key, and
///     reads none of these bytes: it only bounds their sizes.
/// </summary>
/// <param name="WrappedKey">The vault key, encrypted on the device; its format is the device's.</param>
/// <param name="Salt">The Argon2id salt, fresh for every envelope.</param>
/// <param name="OpsLimit">The Argon2id operations limit.</param>
/// <param name="MemLimit">The Argon2id memory limit, in bytes.</param>
public sealed record WrappedVaultKey(byte[] WrappedKey, byte[] Salt, int OpsLimit, long MemLimit)
{
    /// <summary>The longest wrapped key kept: far more than a 32-byte key with its nonce, tag and format need.</summary>
    public const int MaximumWrappedKeyLength = 1024;

    /// <summary>Argon2's shortest salt.</summary>
    public const int MinimumSaltLength = 8;

    public const int MaximumSaltLength = 64;

    /// <summary>libsodium's smallest Argon2id operations limit.</summary>
    public const int MinimumOpsLimit = 1;

    /// <summary>libsodium's smallest Argon2id memory limit, 8 KiB.</summary>
    public const long MinimumMemLimit = 8 * 1024;

    /// <summary>4 TiB: no device derives a key with more.</summary>
    public const long MaximumMemLimit = 4L * 1024 * 1024 * 1024 * 1024;

    /// <summary>Whether every part is within the bounds the server keeps.</summary>
    public bool IsWithinBounds =>
        WrappedKey is { Length: > 0 and <= MaximumWrappedKeyLength }
        && Salt is { Length: >= MinimumSaltLength and <= MaximumSaltLength }
        && OpsLimit >= MinimumOpsLimit
        && MemLimit is >= MinimumMemLimit and <= MaximumMemLimit;
}

/// <summary>
///     A content key made on the device, wrapped by the vault key (System Requirements Document §4.4, FR-VK-15): the
///     identifier every item it encrypts names (FR-VK-16), and the key, encrypted.
/// </summary>
/// <param name="PublicId">The key's identifier, a UUID made on the device.</param>
/// <param name="WrappedKey">The content key, encrypted with the vault key on the device; never readable here.</param>
public sealed record WrappedContentKey(Guid PublicId, byte[] WrappedKey)
{
    public const int MaximumWrappedKeyLength = WrappedVaultKey.MaximumWrappedKeyLength;

    /// <summary>Whether it has an identifier and a wrapped key of a size the server keeps.</summary>
    public bool IsWithinBounds =>
        PublicId != Guid.Empty && WrappedKey is { Length: > 0 and <= MaximumWrappedKeyLength };
}

/// <summary>
///     A vault's keys as the device that creates it sends them (UC-09 step 4, FR-VK-01 to FR-VK-04): the passphrase and
///     recovery envelopes, and the first content keys, the personal one and one per project.
/// </summary>
public sealed record NewVault(
    WrappedVaultKey Passphrase,
    WrappedVaultKey Recovery,
    IReadOnlyList<WrappedContentKey> ContentKeys)
{
    /// <summary>The most content keys a vault is created with: the personal one and one per project.</summary>
    public const int MaximumContentKeys = 1000;

    /// <summary>
    ///     Whether both envelopes and every content key are within bounds, there is at least one content key and at most
    ///     <see cref="MaximumContentKeys" />, and no two share an identifier.
    /// </summary>
    public bool IsWithinBounds =>
        Passphrase.IsWithinBounds
        && Recovery.IsWithinBounds
        && ContentKeys is { Count: > 0 and <= MaximumContentKeys }
        && ContentKeys.All(key => key.IsWithinBounds)
        && ContentKeys.Select(key => key.PublicId).Distinct().Count() == ContentKeys.Count;
}
