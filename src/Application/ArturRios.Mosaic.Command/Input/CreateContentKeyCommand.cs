using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Storing a new project's content key (UC-28 step 3, FR-VK-15): <c>PUT /api/keys/{id}</c>, with the key wrapped by the
///     vault key on the device, which the server can never open (FR-VK-14). The account's full devices fetch it with
///     <c>GET /api/keys</c> and open it with the vault key they hold, so the project's items reach them. None of it is
///     ever logged (NFR-10).
/// </summary>
/// <remarks>
///     The account and the device kind come from the device's access token, which the controller sets and never binds
///     from the request, so a device only ever stores its own account's keys.
/// </remarks>
public class CreateContentKeyCommand : BaseCommand
{
    /// <summary>The calling device's account, from its access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device's kind, from its access token: an agent device may not create keys.</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>The key's identifier, a UUID made on the device, from the route.</summary>
    public string? Id { get; set; }

    /// <summary><c>Project</c>: a key made on its own is a project's; the personal key comes with the vault.</summary>
    public string? Kind { get; set; }

    /// <summary>The content key, wrapped by the vault key on the device, in base64.</summary>
    public string? WrappedKey { get; set; }
}
