using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.SignalR;

namespace ArturRios.Mosaic.WebApi.Hubs;

/// <summary>
///     The sync hub at <c>/hubs/sync</c> (System Requirements Document §5.8): the server tells connected devices
///     that something changed, and they fetch it. Every connection is authenticated by a device session's access
///     token, as every request is; a connection without a valid one is refused before it reaches the hub.
/// </summary>
/// <remarks>
///     Each connection joins its account's group and its device's group, which is how the sync use cases address
///     their messages. The messages themselves (FR-SY-*) arrive with those use cases.
/// </remarks>
public sealed class SyncHub : Hub
{
    public const string Path = "/hubs/sync";

    public static string AccountGroup(Guid accountId) => $"account:{accountId}";

    public static string DeviceGroup(Guid deviceId) => $"device:{deviceId}";

    public override async Task OnConnectedAsync()
    {
        if (Context.GetHttpContext()?.GetUser<DeviceSessionUser>() is not { } device)
        {
            // Unreachable while the authentication middleware guards the hub's paths; kept so the hub is never
            // the one place a missing user goes unnoticed.
            Context.Abort();

            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, AccountGroup(device.AccountId));
        await Groups.AddToGroupAsync(Context.ConnectionId, DeviceGroup(device.DeviceId));

        MosaicMetrics.HubConnected();

        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.GetHttpContext()?.GetUser<DeviceSessionUser>() is not null)
        {
            MosaicMetrics.HubDisconnected();
        }

        return base.OnDisconnectedAsync(exception);
    }
}
