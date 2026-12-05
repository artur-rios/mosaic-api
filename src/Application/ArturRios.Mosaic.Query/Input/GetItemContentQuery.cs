using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     An item's current revision (UC-15 step 5, FR-SY-01): <c>GET /api/items/{id}/content</c>, its encrypted content and
///     what the device needs to verify it (FR-SY-21): the signing device, the signature, the content key, the base. The
///     calling device's account, identifier and kind come from its access token.
/// </summary>
public class GetItemContentQuery : BaseQuery
{
    /// <summary>The calling device's account.</summary>
    public Guid AccountId { get; init; }

    /// <summary>The calling device.</summary>
    public Guid DeviceId { get; init; }

    /// <summary>The calling device's kind: an agent device receives only its projects' items (FR-SY-22).</summary>
    public DeviceKind DeviceKind { get; init; } = DeviceKind.Full;

    /// <summary>The item, from the route.</summary>
    public Guid ItemId { get; init; }
}
