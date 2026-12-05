using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     The change feed (UC-15 step 5, AF-02, AF-03; FR-SY-09, FR-SY-11): <c>GET /api/changes?since=&amp;limit=</c>, the
///     items whose current revision is newer than <see cref="Since" />, in revision order. The calling device's account,
///     identifier and kind come from its access token.
/// </summary>
public class GetChangesQuery : BaseQuery
{
    public const int DefaultLimit = 500;
    public const int MaximumLimit = 1000;

    /// <summary>The calling device's account.</summary>
    public Guid AccountId { get; init; }

    /// <summary>The calling device.</summary>
    public Guid DeviceId { get; init; }

    /// <summary>The calling device's kind: an agent device receives only its projects' items (FR-SY-22).</summary>
    public DeviceKind DeviceKind { get; init; } = DeviceKind.Full;

    /// <summary>The last revision the device has seen: the cursor of its previous page, or 0 for everything.</summary>
    public long Since { get; init; }

    /// <summary>How many changes a page holds at most, from 1 to <see cref="MaximumLimit" />.</summary>
    public int Limit { get; init; } = DefaultLimit;
}
