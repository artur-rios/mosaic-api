using ArturRios.Mosaic.Shared.Sync;
using Microsoft.AspNetCore.SignalR;

namespace ArturRios.Mosaic.WebApi.Hubs;

/// <summary>
///     <see cref="ILiveConnections" /> over the sync hub: tells an account's devices, or one removed device,
///     <see cref="DeviceSignedOut" /> through their group (FR-DV-03), then closes their connections, which
///     <see cref="SyncHubConnections" /> knows; and
///     tells the device that opened a pairing <see cref="PairingRequested" /> through its own group (FR-VK-10).
/// </summary>
/// <remarks>Never fails: a message that cannot be sent is logged by its failure's type, and the connections close anyway.</remarks>
public sealed class SyncHubLiveConnections(
    IHubContext<SyncHub> hub,
    SyncHubConnections connections,
    ILogger<SyncHubLiveConnections> logger) : ILiveConnections
{
    /// <summary>The hub message a device receives before its connection is closed (System Requirements Document §5.8).</summary>
    public const string DeviceSignedOut = "DeviceSignedOut";

    /// <summary>The hub message the device that opened a pairing receives when a new device asks to pair (§5.8, UC-11).</summary>
    public const string PairingRequested = "PairingRequested";

    /// <summary>Why the devices were signed out: their account was closed (UC-08).</summary>
    public const string AccountClosed = "AccountClosed";

    /// <summary>Why a device was signed out: another device of its account removed it (UC-14).</summary>
    public const string DeviceRemoved = "DeviceRemoved";

    public async Task CloseAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        try
        {
            await hub.Clients.Group(SyncHub.AccountGroup(accountId))
                .SendAsync(DeviceSignedOut, new { reason = AccountClosed }, cancellationToken);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not tell a closed account's devices they are signed out ({Failure})",
                exception.GetType().Name);
        }

        var closing = connections.Of(accountId);

        foreach (var connection in closing)
        {
            connection.Abort();
        }

        logger.LogInformation("Closed {Count} live connections of a closed account", closing.Count);
    }

    public async Task SignOutDeviceAsync(Guid accountId, Guid deviceId, CancellationToken cancellationToken)
    {
        try
        {
            await hub.Clients.Group(SyncHub.DeviceGroup(deviceId))
                .SendAsync(DeviceSignedOut, new { reason = DeviceRemoved }, cancellationToken);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not tell a removed device it is signed out ({Failure})", exception.GetType().Name);
        }

        var closing = connections.Of(accountId, deviceId);

        foreach (var connection in closing)
        {
            connection.Abort();
        }

        logger.LogInformation("Closed {Count} live connections of a removed device", closing.Count);
    }

    public async Task PairingRequestedAsync(Guid deviceId, Guid pairingId, CancellationToken cancellationToken)
    {
        try
        {
            await hub.Clients.Group(SyncHub.DeviceGroup(deviceId))
                .SendAsync(PairingRequested, new { pairingId }, cancellationToken);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not tell a device that a pairing it opened was requested ({Failure})",
                exception.GetType().Name);
        }
    }
}
