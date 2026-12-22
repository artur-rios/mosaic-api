using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     An account's content keys as a full device receives them (UC-10 step 3, FR-VK-15): each wrapped by the vault key,
///     which only the account's unlocked devices hold; and the keys sealed to the calling device when it was paired
///     (UC-11): the vault key for a full device, or its projects' content keys for an agent device. Never logged (NFR-10).
/// </summary>
public class ContentKeysQueryOutput : QueryOutput
{
    /// <summary>
    ///     The vault key's version (UC-59): 1 until a key replacement, one more at each; 0 when the account has no vault.
    ///     A device that holds an older vault key opens the new one sealed to it.
    /// </summary>
    public int VaultKeyVersion { get; init; }

    /// <summary>Every current content key of the vault, sorted by identifier; none for an agent device.</summary>
    public List<ContentKeyOutput> ContentKeys { get; init; } = [];

    /// <summary>The keys sealed to the calling device (FR-VK-18), sorted by content key; none for a device signed in.</summary>
    public List<SealedKeyGrantOutput> SealedKeys { get; init; } = [];

    /// <summary>
    ///     When the server deleted the vault after its subscription ended (UC-76 step 3), answered with 410 instead of the
    ///     keys; <see langword="null" /> otherwise.
    /// </summary>
    public DateTimeOffset? VaultDeletedAt { get; init; }
}

/// <summary>
///     A key sealed to the calling device: the vault key, or a project's content key with its identifier and kind, as a
///     libsodium sealed box in base64 that only the device opens.
/// </summary>
public class SealedKeyGrantOutput
{
    /// <summary><c>VaultKey</c> or <c>ContentKey</c>.</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>The content key it holds; none for the vault key.</summary>
    public Guid? ContentKeyId { get; init; }

    /// <summary>The content key's kind, <c>Project</c> for an agent device's; none for the vault key.</summary>
    public string? ContentKeyKind { get; init; }

    /// <summary>The content key this one replaces (UC-59), when a key replacement stored it; none otherwise.</summary>
    public Guid? Replaces { get; init; }

    public string SealedKey { get; init; } = string.Empty;
}

/// <summary>
///     A content key: the identifier its items name (FR-VK-16), its kind, and the key wrapped by the vault key, in
///     base64.
/// </summary>
public class ContentKeyOutput
{
    public Guid Id { get; init; }

    /// <summary><c>Personal</c> for the vault's one personal key, <c>Project</c> for a project's.</summary>
    public string Kind { get; init; } = string.Empty;

    public string WrappedKey { get; init; } = string.Empty;

    /// <summary>
    ///     The key this one replaces (UC-59 step 3), a key a removed device held, which stays until nothing uses it; none
    ///     for a key made otherwise.
    /// </summary>
    public Guid? Replaces { get; init; }
}
