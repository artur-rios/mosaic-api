using ArturRios.Mosaic.Shared.Sync;
using Microsoft.AspNetCore.SignalR;

namespace ArturRios.Mosaic.WebApi.Hubs;

/// <summary>
///     <see cref="ILiveConnections" /> over the sync hub: tells an account's devices <see cref="DeviceSignedOut" />
///     through its group (FR-DV-03), then closes their connections, which <see cref="SyncHubConnections" /> knows.
/// </summary>
/// <remarks>Never fails: a message that cannot be sent is logged by its failure's type, and the connections close anyway.</remarks>
public sealed class SyncHubLiveConnections(
    IHubContext<SyncHub> hub,
    SyncHubConnections connections,
    ILogger<SyncHubLiveConnections> logger) : ILiveConnections
{
    /// <summary>The hub message a device receives before its connection is closed (System Requirements Document §5.8).</summary>
    public const string DeviceSignedOut = "DeviceSignedOut";

    /// <summary>Why the devices were signed out: their account was closed (UC-08).</summary>
    public const string AccountClosed = "AccountClosed";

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
}
