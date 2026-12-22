using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     A page of the change feed (UC-15, FR-SY-09, FR-SY-11): the items whose current revision is newer than the cursor
///     asked for, oldest first, and the cursor to ask from next. An item appears once, at its current revision; what it
///     holds is fetched from <c>GET /api/items/{id}/content</c>.
/// </summary>
public class ChangesQueryOutput : QueryOutput
{
    public List<ItemChangeOutput> Changes { get; init; } = [];

    /// <summary>The last revision in this page, or the one asked from when the page is empty: the next page's <c>since</c>.</summary>
    public long Cursor { get; init; }

    /// <summary>Whether more changes follow this page.</summary>
    public bool More { get; init; }

    /// <summary>
    ///     When the server deleted the vault after its subscription ended (UC-76 step 3), answered with 410 instead of the
    ///     feed; <see langword="null" /> otherwise.
    /// </summary>
    public DateTimeOffset? VaultDeletedAt { get; init; }
}

/// <summary>
///     An item at its current revision, as the change feed lists it: no content and no name, which are encrypted. An item
///     deleted permanently (UC-52, UC-53) is listed at the revision of its deletion, with <see cref="DeletedAt" />, no
///     size and no trash time: the device removes its copy.
/// </summary>
public class ItemChangeOutput
{
    public Guid Id { get; init; }

    public long Revision { get; init; }

    /// <summary>The content key the item is encrypted with (FR-VK-16).</summary>
    public Guid ContentKeyId { get; init; }

    /// <summary>The encrypted content's size, in bytes.</summary>
    public long Size { get; init; }

    /// <summary>When the item was put in the Trash; none when it is not there.</summary>
    public DateTimeOffset? TrashedAt { get; init; }

    /// <summary>When the server stored the revision, or deleted the item.</summary>
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>When the item was deleted permanently; none while it exists.</summary>
    public DateTimeOffset? DeletedAt { get; init; }
}
