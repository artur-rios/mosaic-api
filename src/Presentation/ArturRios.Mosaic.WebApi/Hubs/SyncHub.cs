using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.WebApi.Hubs;

/// <summary>
///     The sync hub at <c>/hubs/sync</c> (System Requirements Document §5.8): the server tells connected devices
///     that something changed, and they fetch it. Every connection is authenticated by a device session's access
///     token, as every request is; a connection without a valid one is refused before it reaches the hub.
/// </summary>
/// <remarks>
///     <para>
///         Each connection joins its account's group and its device's group, which is how the sync use cases address
///         their messages; a full device's connection also joins its account's full devices' group, which receives
        ///         <c>ItemsChanged</c> (UC-15).
///     </para>
///     <para>
///         Each connection is also recorded in <see cref="SyncHubConnections" />, so closing the account (UC-08) or
///         removing the device (UC-14) can close it. A connection whose token was accepted just before its account was closed could be recorded just
///         after the closure looked: so once recorded, it checks that its device's session is still there, and closes
///         itself when it is not.
///     </para>
///     <para>
///         A live connection is activity: the device's last activity is recorded (<see cref="DeviceActivity" />), at most
///         once per <see cref="DeviceActivity.Granularity" />.
///     </para>
/// </remarks>
public sealed class SyncHub(
    SyncHubConnections connections,
    IAsyncReadOnlyRepository<DeviceSession, long> sessions,
    DeviceActivity activity)
    : Hub
{
    public const string Path = "/hubs/sync";

    public static string AccountGroup(Guid accountId) => $"account:{accountId}";

    public static string DeviceGroup(Guid deviceId) => $"device:{deviceId}";

    /// <summary>
    ///     The account's full devices' group, which receives every item's <c>ItemsChanged</c>; an agent device receives
    ///     its projects' ones through its own device group (FR-SY-22).
    /// </summary>
    public static string FullDevicesGroup(Guid accountId) => $"account-full:{accountId}";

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

        if (device.Kind == DeviceKind.Full)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, FullDevicesGroup(device.AccountId));
        }

        connections.Add(device.AccountId, device.DeviceId, Context);

        MosaicMetrics.HubConnected();

        var live = await sessions.Query().AnyAsync(session =>
            session.EndedAt == null
            && session.Device.PublicId == device.DeviceId
            && session.Device.Account.PublicId == device.AccountId, Context.ConnectionAborted);

        if (!live)
        {
            Context.Abort();
        }
        else
        {
            await activity.RecordAsync(device.AccountId, device.DeviceId, Context.ConnectionAborted);
        }

        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);

        if (Context.GetHttpContext()?.GetUser<DeviceSessionUser>() is not null)
        {
            MosaicMetrics.HubDisconnected();
        }

        return base.OnDisconnectedAsync(exception);
    }
}
