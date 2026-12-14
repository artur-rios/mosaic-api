using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     A content key of an account's vault (System Requirements Document §4.4, FR-VK-15): made on a device, identified by
///     the UUID every item it encrypts names (FR-VK-16), and kept only wrapped by the vault key, which the server never
///     holds.
/// </summary>
/// <remarks>Its bytes are never logged (NFR-10).</remarks>
public class ContentKey : Entity<long>
{
    /// <summary>The key's identifier, made on the device; unique in its account.</summary>
    public Guid PublicId { get; set; }

    public long AccountId { get; set; }

    public Account Account { get; set; } = null!;

    /// <summary>The content key, wrapped by the vault key on the device.</summary>
    public byte[] WrappedKey { get; set; } = [];

    /// <summary>
    ///     Whether it encrypts the personal items or a project's: an account has at most one personal key that is not
    ///     retired, which a device joining the vault keeps as its personal one (UC-10).
    /// </summary>
    public ContentKeyKind Kind { get; set; }

    /// <summary>
    ///     When a key replacement retired it (UC-59): it encrypts no item any more, and its wrapped bytes are deleted; the
    ///     row stays, so the tombstones of items it once encrypted still name it.
    /// </summary>
    public DateTimeOffset? RetiredAt { get; set; }

    /// <summary>
    ///     The key this one replaces (UC-59 step 3, FR-VK-19): set when a key replacement stores it as the successor of a
    ///     key a removed device held, so every device learns which new key takes the old one's place. Kept after the old
    ///     key is retired. <see langword="null" /> for a key made otherwise.
    /// </summary>
    public long? ReplacesId { get; set; }

    public ContentKey? Replaces { get; set; }

    /// <summary>
    ///     When its successor was stored (UC-59 step 3): from then on no upload names it (FR-VK-19), the devices re-encrypt
    ///     what it encrypts with the successor, and it is retired once nothing uses it. <see langword="null" /> while it has
    ///     no successor.
    /// </summary>
    public DateTimeOffset? ReplacedAt { get; set; }

    /// <summary>Whether it is still kept: not retired. A replaced key is kept until nothing uses it.</summary>
    public bool IsLive => RetiredAt is null;

    /// <summary>Whether a new upload may name it: kept, and not replaced (UC-59).</summary>
    public bool IsCurrent => RetiredAt is null && ReplacedAt is null;

    /// <summary>
    ///     Retires the key at <paramref name="now" /> (UC-59 step 5): its wrapped bytes are deleted, so not even the server
    ///     holds it any more. The caller has checked that no item kept uses it.
    /// </summary>
    /// <exception cref="InvalidOperationException">It has no successor: a key is retired only once it is replaced.</exception>
    public void Retire(DateTimeOffset now)
    {
        if (ReplacedAt is null)
        {
            throw new InvalidOperationException("Only a replaced key is retired.");
        }

        RetiredAt ??= now;
        WrappedKey = [];
    }

    /// <summary>The content key <paramref name="key" /> of the account <paramref name="accountId" />.</summary>
    /// <exception cref="ArgumentException"><paramref name="key" /> is outside the bounds the server keeps.</exception>
    public static ContentKey Of(long accountId, WrappedContentKey key)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (!key.IsWithinBounds)
        {
            throw new ArgumentException("The content key is not one the server keeps.", nameof(key));
        }

        return new ContentKey
        {
            PublicId = key.PublicId,
            AccountId = accountId,
            WrappedKey = key.WrappedKey,
            Kind = key.Kind
        };
    }
}
