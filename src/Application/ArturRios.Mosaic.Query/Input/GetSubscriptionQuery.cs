using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     The calling device's account's subscription (UC-72 AF-03): <c>GET /api/subscription</c>. Both identifiers come from
///     the device's access token, so a device reads only its own account's.
/// </summary>
public class GetSubscriptionQuery : BaseQuery
{
    /// <summary>The calling device's account.</summary>
    public Guid AccountId { get; init; }

    /// <summary>The calling device's kind: an agent device may not read it (System Requirements Document §7).</summary>
    public DeviceKind DeviceKind { get; init; } = DeviceKind.Full;
}
