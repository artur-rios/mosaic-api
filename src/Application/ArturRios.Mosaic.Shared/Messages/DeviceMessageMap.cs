using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="DeviceMessages" /> message answers with.</summary>
public static class DeviceMessageMap
{
    public static IReadOnlyDictionary<string, int> Statuses { get; } = new Dictionary<string, int>
    {
        [DeviceMessages.DevicesRead] = HttpStatusCodes.Ok,
        [DeviceMessages.DeviceRemoved] = HttpStatusCodes.Ok,
        [DeviceMessages.AgentDeviceCannotRemove] = HttpStatusCodes.Forbidden,
        // The request is well formed and the caller may remove devices: it names the one device it cannot, its own,
        // which the app answers by offering to sign out (UC-14 AF-01).
        [DeviceMessages.CurrentDeviceCannotBeRemoved] = HttpStatusCodes.Conflict,
        [DeviceMessages.DeviceNotFound] = HttpStatusCodes.NotFound,
        [DeviceMessages.RemovalUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [DeviceMessages.ProjectsAdded] = HttpStatusCodes.Ok,
        [DeviceMessages.ProjectTakenAway] = HttpStatusCodes.Ok,
        [DeviceMessages.ProjectAlreadyTakenAway] = HttpStatusCodes.Ok,
        [DeviceMessages.AgentDeviceCannotChangeProjects] = HttpStatusCodes.Forbidden,
        // The device exists: it is not one whose projects change (UC-60 is an agent device's).
        [DeviceMessages.FullDeviceHasNoProjects] = HttpStatusCodes.BadRequest,
        // The app answers by offering to remove the device instead (UC-60 AF-01).
        [DeviceMessages.AgentLastProject] = HttpStatusCodes.Conflict,
        [DeviceMessages.ProjectKeyReplaced] = HttpStatusCodes.Conflict,
        [DeviceMessages.ProjectsUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [VaultMessages.ContentKeyNotFound] = HttpStatusCodes.NotFound,
        [VaultMessages.KeyReplacementHeldElsewhere] = HttpStatusCodes.Conflict,
        [IdentityMessages.TooManyAttempts] = HttpStatusCodes.TooManyRequests,
        [AccountMessages.AccountNotFound] = HttpStatusCodes.NotFound
    };
}
