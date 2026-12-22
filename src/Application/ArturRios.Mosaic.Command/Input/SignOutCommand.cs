using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     A device signing itself out (UC-06 step 2, FR-AC-13): <c>DELETE /api/sessions/current</c>. It names the device
///     its access token speaks for, which the controller sets from the authenticated device and never binds from the
///     request, so a device can only ever sign itself out.
/// </summary>
public class SignOutCommand : BaseCommand
{
    /// <summary>The account's public identifier, from the access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The device's public identifier, from the access token.</summary>
    public Guid DeviceId { get; set; }
}
