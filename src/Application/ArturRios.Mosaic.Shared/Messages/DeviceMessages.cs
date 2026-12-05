namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The messages of the device endpoints (System Requirements Document §5.4), in Mosaic's words.</summary>
public static class DeviceMessages
{
    // UC-14: managing devices (FR-DV-01 to FR-DV-03).
    public const string DevicesRead = "Here are the account's devices.";
    public const string DeviceRemoved =
        "The device is removed: its session has ended, and it removes its keys and its session at its next contact.";
    public const string AgentDeviceCannotRemove = "An agent device cannot remove devices. Use a full device.";
    public const string CurrentDeviceCannotBeRemoved =
        "This is the device you are using. Sign it out instead: removing is for the account's other devices.";
    public const string DeviceNotFound = "This account has no such device.";
    public const string RemovalUnavailable = "The device cannot be removed right now. Nothing changed. Try again later.";
}
