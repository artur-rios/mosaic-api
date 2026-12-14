using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Taking a project from an agent device (UC-60 step 3, FR-DV-06): <c>DELETE /api/devices/{id}/keys/{keyId}</c>. The
///     calling device's account, identifier and kind come from its access token, never from the request.
/// </summary>
public class TakeProjectCommand : BaseCommand
{
    public Guid AccountId { get; set; }

    public Guid DeviceId { get; set; }

    /// <summary>The calling device's kind: only a full device changes a device's projects.</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>The agent device, from the route.</summary>
    public Guid TargetDeviceId { get; set; }

    /// <summary>The project's content key, from the route.</summary>
    public string? KeyId { get; set; }
}
