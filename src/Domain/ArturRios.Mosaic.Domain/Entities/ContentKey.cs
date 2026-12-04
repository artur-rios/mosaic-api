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

    /// <summary>When a key replacement retired it (UC-59); a retired key encrypts no item and is deleted.</summary>
    public DateTimeOffset? RetiredAt { get; set; }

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
