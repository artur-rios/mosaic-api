using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Opening a pairing from an unlocked full device (UC-11 steps 1–2, FR-VK-09): <c>POST /api/pairings</c>, with the
///     new device's kind and, for an agent device, its projects' content key identifiers.
/// </summary>
/// <remarks>
///     The account, the device and its kind come from the device's access token, which the controller sets and never
///     binds from the request.
/// </remarks>
public class OpenPairingCommand : BaseCommand
{
    public Guid AccountId { get; set; }

    public Guid DeviceId { get; set; }

    /// <summary>The calling device's kind: an agent device may not add devices.</summary>
    public Domain.Enums.DeviceKind CallerKind { get; set; } = Domain.Enums.DeviceKind.Full;

    /// <summary><c>Full</c> or <c>Agent</c>: what the new device becomes.</summary>
    public string? DeviceKind { get; set; }

    /// <summary>For an agent device, the content key identifiers of the projects it gets; none for a full device.</summary>
    public List<string>? ContentKeyIds { get; set; }
}

/// <summary>
///     A new device asking to pair (UC-11 step 3, FR-VK-09, FR-VK-10): <c>PUT /api/pairings/request</c>, anonymous, with
///     the typed code, or with the pairing's identifier and the secret its QR code carries, and the device's name,
///     platform, client and public keys. Neither the code nor the secret is ever logged (NFR-10).
/// </summary>
public class RequestPairingCommand : BaseCommand
{
    /// <summary>The 8-character code shown on the other device, typed with or without its hyphen.</summary>
    public string? Code { get; set; }

    /// <summary>The pairing's identifier, from its QR code, with <see cref="Secret" />.</summary>
    public string? PairingId { get; set; }

    /// <summary>The one-time secret from the QR code.</summary>
    public string? Secret { get; set; }

    /// <summary>The device asking to pair: its kind is the pairing's.</summary>
    public RegisterDeviceInput? Device { get; set; }
}

/// <summary>
///     The User's answer on the device that opened the pairing (UC-11 steps 4–5, AF-03):
///     <c>PUT /api/pairings/{id}/approval</c>, approving with the keys sealed to the new device, or declining.
/// </summary>
public class ApprovePairingCommand : BaseCommand
{
    public Guid AccountId { get; set; }

    public Guid DeviceId { get; set; }

    public Domain.Enums.DeviceKind CallerKind { get; set; } = Domain.Enums.DeviceKind.Full;

    /// <summary>The pairing, from the route.</summary>
    public Guid PairingId { get; set; }

    /// <summary>Whether the User approves; false declines, or closes a pairing no device asked for yet.</summary>
    public bool? Approved { get; set; }

    /// <summary>With an approval: each key the pairing hands over, sealed to the new device's X25519 public key.</summary>
    public List<SealedKeyInput>? SealedKeys { get; set; }
}

/// <summary>
///     A key sealed to a device, as the approving device sends it (UC-11), or a key replacement (UC-59): the vault key for a
///     full device, a project's content key for an agent device.
/// </summary>
public class SealedKeyInput
{
    /// <summary>In a vault key's replacement (UC-59), the device it is sealed to, by its identifier.</summary>
    public string? DeviceId { get; set; }

    /// <summary>The project's content key it holds, for an agent device; none for the vault key.</summary>
    public string? ContentKeyId { get; set; }

    /// <summary>The libsodium sealed box, in base64.</summary>
    public string? SealedKey { get; set; }
}

/// <summary>
///     The new device claiming its pairing (UC-11 step 6, FR-AC-09): <c>POST /api/pairings/claim</c>, anonymous, with the
///     pairing's identifier and the claim token its request was answered with. Asked again until the User decides.
/// </summary>
public class ClaimPairingCommand : BaseCommand
{
    public string? PairingId { get; set; }

    public string? ClaimToken { get; set; }
}
