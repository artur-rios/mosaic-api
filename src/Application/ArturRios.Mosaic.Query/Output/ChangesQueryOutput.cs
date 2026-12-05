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
}

/// <summary>An item at its current revision, as the change feed lists it: no content and no name, which are encrypted.</summary>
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

    /// <summary>When the server stored the revision.</summary>
    public DateTimeOffset UpdatedAt { get; init; }
}
