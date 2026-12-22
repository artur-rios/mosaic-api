using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     The calling device's account's devices (UC-14 step 1, FR-DV-01): <c>GET /api/devices</c>. Every identifier comes
///     from the device's access token, so a device lists only its own account's devices.
/// </summary>
public class GetDevicesQuery : BaseQuery
{
    /// <summary>The calling device's account.</summary>
    public Guid AccountId { get; init; }

    /// <summary>The calling device, which the list marks as the current one.</summary>
    public Guid DeviceId { get; init; }

    /// <summary>
    ///     The calling device's kind: an agent device lists the devices too, the matrix's "own vault", but sees only its own
    ///     projects and no key replacement (System Requirements Document §7).
    /// </summary>
    public DeviceKind DeviceKind { get; init; } = DeviceKind.Full;
}
