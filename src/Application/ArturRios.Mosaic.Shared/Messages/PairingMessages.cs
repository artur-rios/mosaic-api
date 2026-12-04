namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The messages of the pairing endpoints (System Requirements Document §5.3, UC-11), in Mosaic's words.</summary>
public static class PairingMessages
{
    // Opening a pairing (UC-11 steps 1–2).
    public const string PairingOpened = "The pairing is open: show its QR code or its code to the new device.";
    public const string AgentDeviceCannotPair = "An agent device cannot add devices. Use a full device.";
    public const string DeviceKindInvalid = "Choose whether the new device is a full device or an agent device.";
    public const string ProjectsRequired = "Choose at least one project for an agent device.";
    public const string FullDeviceTakesNoProjects = "A full device receives the whole vault: choose no projects.";
    public const string TooManyProjects = "An agent device is paired with at most 1000 projects at once.";
    public const string ProjectUnknown = "A chosen project's key is not one of this vault's projects.";
    public const string PairingUnavailable = "Pairing is unavailable right now. Try again later.";

    // Requesting it from the new device (UC-11 step 3, AF-02, AF-04).
    public const string PairingSecretRequired = "Enter the code shown on the other device, or scan its QR code.";
    public const string PairingCodeInvalid = "A pairing code has 8 letters and digits, such as 7KQM-4WXD.";
    public const string PairingNotFound =
        "This code does not work. Check it, or start again on the device you pair from.";
    public const string PairingExpired = "This pairing has expired. Start again on the device you pair from.";
    public const string PairingAlreadyRequested =
        "Another device already asked to pair with this code. Start again on the device you pair from.";
    public const string AgentDeviceMustBeCli = "Only the Mosaic CLI can join as an agent device.";
    public const string PairingRequested = "This device asked to pair: approve it on the device you pair from.";

    // Reading, approving or declining it on the device that opened it (UC-11 steps 4–5, AF-03).
    public const string PairingRead = "Here is the pairing.";
    public const string PairingNotRequested = "No device has asked to pair yet.";
    public const string PairingFinished = "This pairing is finished: it was approved, declined, used or has expired.";
    public const string ApprovalRequired = "Approve or decline the device.";
    public const string SealedKeysInvalid = "The sealed keys are not the ones this pairing hands over.";
    public const string PairingApproved = "The device is approved: it finishes joining by itself.";
    public const string PairingClosed = "The pairing is closed: no device can use it.";

    // Claiming it on the new device (UC-11 step 6, AF-01, AF-03).
    public const string ClaimRequired = "The pairing and its claim token are missing.";
    public const string PairingWaiting = "Waiting for approval on the device you pair from.";
    public const string PairingDeclined = "The device you pair from declined this pairing.";
    public const string PairingClaimed = "This device has joined the vault.";
}
