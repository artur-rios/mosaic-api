using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Removing another device of the account (UC-14 steps 2–3, FR-DV-02, FR-DV-03): <c>DELETE /api/devices/{id}</c>. The
///     calling device's account, identifier and kind come from its access token, which the controller sets and never
///     binds from the request, so a device only ever removes a device of its own account.
/// </summary>
public class RemoveDeviceCommand : BaseCommand
{
    /// <summary>The calling device's account, from its access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device, from its access token: it cannot remove itself (UC-14 AF-01).</summary>
    public Guid DeviceId { get; set; }

    /// <summary>The calling device's kind, from its access token: an agent device may not remove devices (AF-04).</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>The device to remove, from the route.</summary>
    public Guid RemovedDeviceId { get; set; }
}
