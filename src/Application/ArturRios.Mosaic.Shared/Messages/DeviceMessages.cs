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

    // UC-60: changing an agent device's projects (FR-DV-06).
    public const string ProjectsAdded = "The projects are the agent device's: their keys are sealed to it.";
    public const string ProjectTakenAway =
        "The project is taken from the agent device: its key is due to be replaced, and the device no longer receives it.";
    public const string ProjectAlreadyTakenAway = "The agent device did not hold that project's key. Nothing changed.";
    public const string AgentDeviceCannotChangeProjects =
        "An agent device cannot change devices' projects. Use a full device.";
    public const string FullDeviceHasNoProjects =
        "A full device holds every project: only an agent device's projects change.";
    public const string AgentLastProject =
        "An agent device keeps at least one project: remove the device instead of taking its last project.";
    public const string ProjectKeyReplaced =
        "That project's key was replaced meanwhile. Nothing changed: read the device's projects again.";
    public const string ProjectsUnavailable =
        "The device's projects cannot be changed right now. Nothing changed. Try again later.";
}
