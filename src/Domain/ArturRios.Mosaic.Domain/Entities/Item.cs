using ArturRios.Data.Relational.Core.Entities;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     The remote's unit of storage (System Requirements Document §4.7): one note, drawing, attachment, folder marker or
///     record, identified by the UUID the device that made it chose, holding only its current revision (FR-SY-12),
///     encrypted on the device with the content key it names (FR-VK-13, FR-VK-16). The server reads none of its content.
/// </summary>
/// <remarks>Made and replaced by <see cref="Account.StoreRevision" />.</remarks>
public class Item : Entity<long>
{
    /// <summary>The item's identifier, made on the device; unique in its account.</summary>
    public Guid PublicId { get; set; }

    public long AccountId { get; set; }

    public Account Account { get; set; } = null!;

    /// <summary>The content key that encrypts it, which decides which agent devices receive it (FR-SY-22).</summary>
    public long ContentKeyId { get; set; }

    public ContentKey ContentKey { get; set; } = null!;

    /// <summary>The number of its current revision, from the account's sequence (FR-SY-09).</summary>
    public long CurrentRevision { get; set; }

    /// <summary>The size of its current encrypted content, in bytes.</summary>
    public long Size { get; set; }

    /// <summary>When it was put in the Trash, as its current revision says; none while it is not there.</summary>
    public DateTimeOffset? TrashedAt { get; set; }

    /// <summary>When its current revision was stored.</summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Its current revision: the only one kept (FR-SY-12).</summary>
    public Revision Revision { get; set; } = null!;
}
