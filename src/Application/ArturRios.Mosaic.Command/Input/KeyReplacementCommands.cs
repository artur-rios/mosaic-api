using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Claiming, renewing or releasing the vault's key replacement (UC-59, FR-VK-21): <c>PUT</c> or
///     <c>DELETE /api/keys/replacement-claim</c>. One full device replaces the vault's keys at a time.
/// </summary>
/// <remarks>The account, the device and its kind come from the device's access token, never from the request.</remarks>
public class ClaimKeyReplacementCommand : BaseCommand
{
    public Guid AccountId { get; set; }

    public Guid DeviceId { get; set; }

    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>True to let the claim go, once the replacement is done or given up.</summary>
    public bool Release { get; set; }
}

/// <summary>
///     The vault key's replacement (UC-59 steps 2–3, FR-VK-19, FR-VK-20): <c>PUT /api/vault/envelopes</c>. Both
///     envelopes around the new vault key, every content key wrapped again by it, a successor for each key due, and the
///     keys sealed to the remaining devices, stored in one operation, over the vault key version the device replaced.
///     None of it is ever logged (NFR-10).
/// </summary>
public class ReplaceVaultKeyCommand : BaseCommand
{
    public Guid AccountId { get; set; }

    public Guid DeviceId { get; set; }

    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>The version of the vault key it replaces, as the device read it.</summary>
    public int? VaultKeyVersion { get; set; }

    /// <summary>The new vault key wrapped by a key derived from the vault passphrase, with a fresh salt.</summary>
    public VaultEnvelopeInput? PassphraseEnvelope { get; set; }

    /// <summary>The new vault key wrapped by a key derived from the new recovery key.</summary>
    public VaultEnvelopeInput? RecoveryEnvelope { get; set; }

    /// <summary>Every content key the vault keeps, wrapped by the new vault key, and the successors, naming what they replace.</summary>
    public List<ContentKeyInput>? ContentKeys { get; set; }

    /// <summary>The keys sealed to the remaining devices.</summary>
    public List<SealedKeyInput>? SealedKeys { get; set; }
}

/// <summary>
///     Sealing keys to one device of the account (UC-59 step 3, FR-VK-18, FR-VK-19): <c>PUT /api/devices/{id}/keys</c>, the
///     vault key to a full device or new content keys to an agent device, by the key replacement's claim holder.
/// </summary>
public class SealKeysCommand : BaseCommand
{
    public Guid AccountId { get; set; }

    public Guid DeviceId { get; set; }

    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>The device the keys are sealed to, from the route.</summary>
    public Guid TargetDeviceId { get; set; }

    public List<SealedKeyInput>? Keys { get; set; }
}

/// <summary>
///     Retiring a replaced content key (UC-59 step 5, FR-VK-19): <c>DELETE /api/keys/{id}</c>, once no item the vault
///     keeps is encrypted with it.
/// </summary>
public class RetireContentKeyCommand : BaseCommand
{
    public Guid AccountId { get; set; }

    public Guid DeviceId { get; set; }

    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>The key, from the route.</summary>
    public string? Id { get; set; }
}
