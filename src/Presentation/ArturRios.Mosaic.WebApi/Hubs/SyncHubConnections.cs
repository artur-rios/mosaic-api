using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace ArturRios.Mosaic.WebApi.Hubs;

/// <summary>
///     The sync hub's open connections on this server, by account and device, so a command can close an account's
///     connections (UC-08 step 4) or a removed device's (UC-14 step 3): SignalR's groups can send to them, but not close
///     them. Each connection is added when it connects
///     and removed when it disconnects, whichever side closes it.
/// </summary>
/// <remarks>
///     It holds this server's connections only, kept in memory: Mosaic's server runs as one instance (Operations &amp;
///     Infrastructure Document). A connection on another instance would still be refused at its next request.
/// </remarks>
public sealed class SyncHubConnections
{
    private readonly ConcurrentDictionary<string, (Guid AccountId, Guid DeviceId, HubCallerContext Context)>
        _connections = new();

    /// <summary>
    ///     Records the connection <paramref name="context" /> of the device <paramref name="deviceId" /> of the account
    ///     <paramref name="accountId" />.
    /// </summary>
    public void Add(Guid accountId, Guid deviceId, HubCallerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _connections[context.ConnectionId] = (accountId, deviceId, context);
    }

    /// <summary>Forgets the connection <paramref name="connectionId" />, once it has closed.</summary>
    public void Remove(string connectionId) => _connections.TryRemove(connectionId, out _);

    /// <summary>The open connections of the devices of the account <paramref name="accountId" />.</summary>
    public IReadOnlyList<HubCallerContext> Of(Guid accountId) =>
        [.. _connections.Values.Where(connection => connection.AccountId == accountId).Select(connection => connection.Context)];

    /// <summary>The open connections of the device <paramref name="deviceId" /> of the account <paramref name="accountId" />.</summary>
    public IReadOnlyList<HubCallerContext> Of(Guid accountId, Guid deviceId) =>
    [
        .. _connections.Values
            .Where(connection => connection.AccountId == accountId && connection.DeviceId == deviceId)
            .Select(connection => connection.Context)
    ];

    /// <summary>The identifiers of the open connections of the device <paramref name="deviceId" />, on any account.</summary>
    public IReadOnlyList<string> IdsOf(Guid deviceId) =>
        [.. _connections.Where(connection => connection.Value.DeviceId == deviceId).Select(connection => connection.Key)];
}
