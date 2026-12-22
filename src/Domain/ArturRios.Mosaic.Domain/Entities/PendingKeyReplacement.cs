using ArturRios.Data.Relational.Core.Entities;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     A key that a removed device held, and that is due to be replaced (UC-14 step 4, FR-VK-19, FR-VK-20): the vault
///     key, which a full device held and with it every content key, or a content key of an agent device's project. The
///     server records it when the device is removed, so every full device of the account learns that the replacement is
///     due, whichever device removed it; the key replacement (UC-59) replaces the key and deletes the record.
/// </summary>
/// <remarks>It holds no key, only which key is due: the server never holds an unwrapped key.</remarks>
public class PendingKeyReplacement : Entity<long>
{
    public long AccountId { get; set; }

    public Account Account { get; set; } = null!;

    /// <summary>
    ///     The content key due, an agent device's project's; <see langword="null" /> for the vault key, which a full
    ///     device held with every content key.
    /// </summary>
    public long? ContentKeyId { get; set; }

    public ContentKey? ContentKey { get; set; }

    /// <summary>When the first device that held the key was removed.</summary>
    public DateTimeOffset DueSince { get; set; }

    /// <summary>Whether it is the vault key's, which covers every key of the vault.</summary>
    public bool IsVaultKey => ContentKeyId is null && ContentKey is null;
}
