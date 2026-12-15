using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Creating the calling device's vault (UC-09 step 4, FR-VK-01 to FR-VK-04, FR-VK-15): <c>POST /api/vault</c>, with
///     the passphrase and recovery envelopes and the first content keys, every key wrapped on the device. Nothing in it
///     can be read without the passphrase or the recovery key, which never leave the device (FR-VK-14); none of it is
///     ever logged (NFR-10).
/// </summary>
/// <remarks>
///     The account and the device kind come from the device's access token, which the controller sets and never binds
///     from the request, so a device only ever creates its own account's vault.
/// </remarks>
public class CreateVaultCommand : BaseCommand
{
    /// <summary>The calling device's account, from its access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device's kind, from its access token: an agent device may not create the vault.</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>The vault key wrapped by a key derived from the vault passphrase.</summary>
    public VaultEnvelopeInput? PassphraseEnvelope { get; set; }

    /// <summary>The vault key wrapped by a key derived from the recovery key.</summary>
    public VaultEnvelopeInput? RecoveryEnvelope { get; set; }

    /// <summary>The personal content key and one per project, each wrapped by the vault key.</summary>
    public List<ContentKeyInput>? ContentKeys { get; set; }

    /// <summary>
    ///     The devices of the vault's previous remote, when the calling device moves the vault here (UC-55 step 2), whose
    ///     public keys still check the history entries and comments they signed there; none for a vault made here.
    /// </summary>
    public List<FormerDeviceInput>? FormerDevices { get; set; }

    /// <summary>
    ///     The version of the vault key the envelopes hold (UC-59), as the device uploading a vault the server deleted
    ///     knows it (UC-76): its devices hold that version, which the vault keeps. Only taken for such a vault; a new one
    ///     starts at 1.
    /// </summary>
    public int? VaultKeyVersion { get; set; }
}

/// <summary>A device of the vault's previous remote, as the device moving the vault carries it (UC-55 step 2).</summary>
public class FormerDeviceInput
{
    /// <summary>Its identifier on the previous remote, a UUID.</summary>
    public string? Id { get; set; }

    /// <summary><c>Full</c> or <c>Agent</c>.</summary>
    public string? Kind { get; set; }

    /// <summary>Its name there; none for a device the previous remote no longer listed.</summary>
    public string? Name { get; set; }

    /// <summary>Its Ed25519 public key, in base64.</summary>
    public string? SigningPublicKey { get; set; }
}

/// <summary>An envelope as the device sends it: the wrapped vault key and the Argon2id derivation's salt and limits.</summary>
public class VaultEnvelopeInput
{
    /// <summary>The vault key, encrypted on the device, in base64.</summary>
    public string? WrappedKey { get; set; }

    /// <summary>The Argon2id salt, in base64.</summary>
    public string? Salt { get; set; }

    /// <summary>The Argon2id operations limit.</summary>
    public int? OpsLimit { get; set; }

    /// <summary>The Argon2id memory limit, in bytes.</summary>
    public long? MemLimit { get; set; }
}

/// <summary>A content key as the device sends it: its identifier, its kind and the key wrapped by the vault key.</summary>
public class ContentKeyInput
{
    /// <summary>The key's identifier, a UUID made on the device.</summary>
    public string? Id { get; set; }

    /// <summary><c>Personal</c> for the personal key, exactly one of the vault's, or <c>Project</c> for a project's.</summary>
    public string? Kind { get; set; }

    /// <summary>The content key, wrapped by the vault key on the device, in base64.</summary>
    public string? WrappedKey { get; set; }

    /// <summary>
    ///     In a key replacement (UC-59 step 3), the identifier of the key this one replaces, a key a removed device held;
    ///     none for any other key.
    /// </summary>
    public string? Replaces { get; set; }
}
