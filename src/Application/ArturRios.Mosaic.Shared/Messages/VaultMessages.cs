namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The messages of the vault and key endpoints (System Requirements Document §5.3), in Mosaic's words.</summary>
public static class VaultMessages
{
    // UC-09: creating the vault's keys (FR-VK-01 to FR-VK-04, FR-VK-15).
    public const string VaultCreated = "The vault's keys are stored.";
    public const string AgentDeviceCannotCreate = "An agent device cannot create the vault. Use a full device.";
    public const string VaultExists = "This account already has a vault. Unlock it with its passphrase.";
    public const string EnvelopesRequired = "Send the passphrase envelope and the recovery envelope.";
    public const string EnvelopeInvalid = "An envelope is not one Mosaic makes.";
    public const string ContentKeysRequired = "Send the vault's content keys: at least the personal one.";
    public const string TooManyContentKeys = "A vault is created with at most 1000 content keys.";
    public const string ContentKeyInvalid = "A content key is not one Mosaic makes.";
    public const string ContentKeyRepeated = "Two content keys have the same identifier.";
    public const string PersonalKeyRequired = "Send exactly one personal content key: every other key is a project's.";
    public const string VaultUnavailable = "The vault cannot be created right now. Try again later.";

    // UC-55: a vault moved here carries the previous remote's devices.
    public const string FormerDeviceInvalid = "A former device is not one Mosaic carries.";
    public const string FormerDeviceRepeated = "Two former devices have the same identifier.";
    public const string TooManyFormerDevices = "A vault is created with at most 1000 former devices.";
    public const string FormerDeviceIsListed = "A former device cannot be one of this account's devices.";

    // UC-76: the vault deleted after its subscription ended, and uploaded again.
    public const string VaultDeleted =
        "The server deleted this vault after its subscription ended. Upload it again from a device that holds it.";
    public const string VaultKeyVersionInvalid = "The vault key's version is a whole number from 1.";
    public const string SubscriptionRequiredToUpload =
        "Uploading the vault again needs an active subscription. Subscribe first.";
    public const string PaymentOverdueToUpload =
        "A payment of the subscription is overdue: pay it in the customer area before uploading the vault again.";

    // UC-10: unlocking the vault on a device (FR-VK-07, FR-VK-15).
    public const string VaultRead = "Here are the vault's envelopes.";
    public const string VaultNotFound = "This account has no vault yet. Create it in the Mosaic app.";
    public const string AgentDeviceCannotReadVault =
        "An agent device cannot read the vault's envelopes. It receives only its projects' keys, through pairing.";
    public const string ContentKeysRead = "Here are the vault's content keys.";

    // UC-12: changing the vault passphrase (FR-VK-11).
    public const string PassphraseEnvelopeReplaced =
        "The vault passphrase changed. Every device keeps its vault key: use the new passphrase on a new device.";
    public const string AgentDeviceCannotChangePassphrase =
        "An agent device cannot change the vault passphrase. Use a full device.";
    public const string PassphraseEnvelopeRequired =
        "Send the new passphrase envelope and the wrapped key of the envelope it replaces.";
    public const string ReplacedKeyInvalid = "The replaced envelope's wrapped key is not one Mosaic makes.";
    public const string PassphraseEnvelopeChanged =
        "The vault passphrase was changed on another device meanwhile. Nothing changed here: enter the current passphrase again.";
    public const string PassphraseChangeUnavailable =
        "The vault passphrase cannot be changed right now. Nothing changed. Try again later.";

    // UC-55: moving the vault to another remote (FR-RM-05).
    public const string VaultMoveRecorded =
        "The move is recorded: the vault's other devices are asked to connect to the new remote.";
    public const string VaultMoveAlreadyRecorded = "The move was already recorded.";
    public const string AgentDeviceCannotMove = "An agent device cannot move the vault. Use a full device.";
    public const string VaultMoveTargetInvalid =
        "Say where the vault went: a Server with its http or https address, a Device, a Folder, Dropbox or OneDrive.";
    public const string VaultMovedElsewhere = "The vault was already moved to another remote.";
    public const string VaultMoveUnavailable = "The move cannot be recorded right now. Try again later.";
    public const string VaultMoveRead = "Here is where the vault was moved.";
    public const string VaultNotMoved = "The vault was not moved.";
    public const string VaultMoved = "The vault was moved to another remote. Connect to it there.";

    // UC-28: a new project's content key (FR-VK-15).
    public const string ContentKeyCreated = "The content key is stored.";
    public const string ContentKeyAlreadyStored = "The content key was already stored.";
    public const string AgentDeviceCannotCreateKey =
        "An agent device cannot create content keys: it cannot create projects. Use a full device.";
    public const string ProjectKeyOnly =
        "Only a project's content key is created on its own: the personal key comes with the vault.";
    public const string ContentKeyTaken = "The vault already has another content key with this identifier.";
    public const string ContentKeyUnavailable = "The content key cannot be stored right now. Try again later.";

    // UC-59: replacing the keys a removed device held (FR-VK-19 to FR-VK-21).
    public const string KeyReplacementClaimed = "The key replacement is this device's until it expires: renew it while working.";
    public const string KeyReplacementHeldElsewhere =
        "Another device of the account is replacing the vault's keys. Wait until it is done.";
    public const string KeyReplacementReleased = "The key replacement is no longer this device's.";
    public const string KeyReplacementNotClaimed =
        "Claim the key replacement first: only the device replacing the keys stores, seals or retires them.";
    public const string AgentDeviceCannotReplaceKeys = "An agent device cannot replace the vault's keys. Use a full device.";
    public const string KeyReplacementUnavailable = "The keys cannot be replaced right now. Nothing changed. Try again later.";
    public const string KeyReplacementInvalid = "The key replacement is not one Mosaic makes.";
    public const string VaultKeyReplaced = "The vault key is replaced, and the keys are sealed to the remaining devices.";
    public const string VaultKeyAlreadyReplaced = "The vault key was already replaced with this one.";
    public const string VaultKeyVersionChanged =
        "The vault key was replaced meanwhile by another device. Nothing changed: read the keys again.";
    public const string ContentKeysChanged =
        "The vault's content keys changed meanwhile. Nothing changed: read them again and wrap every one.";
    public const string VaultKeyNotDue =
        "The vault key is not due to be replaced: no full device was removed. Replace the content keys due instead.";
    public const string ContentKeyNotDue = "That content key is not due to be replaced, or has a successor already.";
    public const string SealedKeysInvalid =
        "A sealed key is not one Mosaic makes, or is for a device that may not hold it.";
    public const string KeysSealed = "The keys are sealed to the device.";
    public const string ContentKeyRetired = "The content key is retired: the server no longer keeps it.";
    public const string ContentKeyNotFound = "The vault has no such content key.";
    public const string ContentKeyNotReplaced = "Only a content key that has a successor is retired.";
    public const string ContentKeyInUse =
        "The content key still encrypts an item the vault keeps: re-encrypt it with its successor first.";
}
