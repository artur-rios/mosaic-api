using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Changing the vault passphrase (UC-12 step 4, FR-VK-11): <c>PUT /api/vault/passphrase-envelope</c>, with the new
///     passphrase envelope, wrapped on the device with a key derived from the new passphrase and a fresh salt, and the
///     wrapped key of the envelope the device read and opened with the current passphrase. Only the passphrase envelope
///     is replaced: the recovery envelope and the content keys stay as they are. Nothing in it can be read without the
///     passphrase, which never leaves the device (FR-VK-14); none of it is ever logged (NFR-10).
/// </summary>
/// <remarks>
///     The account and the device kind come from the device's access token, which the controller sets and never binds
///     from the request, so a device only ever changes its own account's passphrase.
/// </remarks>
public class ReplacePassphraseEnvelopeCommand : BaseCommand
{
    /// <summary>The calling device's account, from its access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device's kind, from its access token: an agent device may not change the passphrase.</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>The vault key wrapped by a key derived from the new passphrase.</summary>
    public VaultEnvelopeInput? PassphraseEnvelope { get; set; }

    /// <summary>
    ///     The wrapped key, in base64, of the passphrase envelope the device read and replaces: the envelope is replaced
    ///     only while it still holds it, so of two devices changing the passphrase at once, the second is told and asks
    ///     again rather than overwriting the first one's change unseen.
    /// </summary>
    public string? ReplacedWrappedKey { get; set; }
}
