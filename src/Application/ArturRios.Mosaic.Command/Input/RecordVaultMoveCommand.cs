using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Recording that the calling device moved the account's vault to another remote (UC-55 step 4, FR-RM-05):
///     <c>PUT /api/vault/move</c>, with where it went.
/// </summary>
/// <remarks>The account, the device and its kind come from the device's access token, never from the request.</remarks>
public class RecordVaultMoveCommand : BaseCommand
{
    /// <summary>The calling device's account, from its access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device, from its access token: the one that moved the vault.</summary>
    public Guid DeviceId { get; set; }

    /// <summary>The calling device's kind, from its access token: an agent device never moves the vault.</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary><c>Server</c>, <c>Device</c>, <c>Folder</c>, <c>Dropbox</c> or <c>OneDrive</c>.</summary>
    public string? Kind { get; set; }

    /// <summary>A server's address; none for a device.</summary>
    public string? Address { get; set; }
}
