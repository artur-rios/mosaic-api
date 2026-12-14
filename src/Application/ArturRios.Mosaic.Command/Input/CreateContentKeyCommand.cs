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

    /// <summary>
    ///     In a key replacement (UC-59 step 3), the identifier of the project key due that this one replaces, a key a
    ///     removed agent device held; the calling device must hold the replacement's claim. None for a new project's key.
    /// </summary>
    public string? Replaces { get; set; }

    /// <summary>
    ///     The version of the vault key that wraps it, as the device holds it (UC-59): a key wrapped by a vault key replaced
    ///     since would open on no device, and is refused. None from a device that does not send it.
    /// </summary>
    public int? VaultKeyVersion { get; set; }

    /// <summary>The calling device, from its access token: a key replacement's keys are stored by its claim's holder.</summary>
    public Guid DeviceId { get; set; }
}
