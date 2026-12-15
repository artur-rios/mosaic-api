using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Moving;
using ArturRios.Mosaic.Shared.Sync;
using Microsoft.AspNetCore.SignalR;

namespace ArturRios.Mosaic.WebApi.Hubs;

/// <summary>
///     <see cref="ILiveConnections" /> over the sync hub: tells an account's devices, or one removed device,
///     <see cref="DeviceSignedOut" /> through their group (FR-DV-03), then closes their connections, which
///     <see cref="SyncHubConnections" /> knows; and
///     tells the device that opened a pairing <see cref="PairingRequested" /> through its own group (FR-VK-10); tells
///     the devices that may receive an item <see cref="ItemsChanged" /> (FR-SY-10, FR-SY-22); and tells an account's
///     devices <see cref="SubscriptionChanged" /> (FR-BL-04).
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

    /// <summary>
    ///     The hub message a device receives when an item it may receive has a new revision (§5.8, UC-15): the item's
    ///     identifier and revision number, which the device then fetches.
    /// </summary>
    public const string ItemsChanged = "ItemsChanged";

    /// <summary>
    ///     The hub message every device of an account receives when its vault was moved to another remote (§5.8, UC-55
    ///     step 5): where to, so it stops syncing here at once.
    /// </summary>
    public const string VaultMoved = "VaultMoved";

    /// <summary>
    ///     The hub message every device of an account receives when its keys were replaced (§5.8, UC-59 step 6): the new
    ///     vault key version, so it fetches its sealed keys and the content keys again.
    /// </summary>
    public const string KeysChanged = "KeysChanged";

    /// <summary>
    ///     The hub message every device of an account receives when its subscription changed (§5.8, UC-75 step 4): the
    ///     subscription as <c>GET /api/subscription</c> shows it, so the app shows the plan and starts or stops syncing.
    /// </summary>
    public const string SubscriptionChanged = "SubscriptionChanged";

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

    public async Task ItemsChangedAsync(Guid accountId, Guid uploaderId, ItemChange change,
        IReadOnlyCollection<Guid> agentDeviceIds, CancellationToken cancellationToken)
    {
        var message = new { items = new[] { new { id = change.Id, revision = change.Revision } } };

        try
        {
            await hub.Clients.GroupExcept(SyncHub.FullDevicesGroup(accountId), connections.IdsOf(uploaderId))
                .SendAsync(ItemsChanged, message, cancellationToken);

            if (agentDeviceIds.Count > 0)
            {
                await hub.Clients.Groups([.. agentDeviceIds.Select(SyncHub.DeviceGroup)])
                    .SendAsync(ItemsChanged, message, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not tell an account's devices an item changed ({Failure})",
                exception.GetType().Name);
        }
    }

    public async Task VaultMovedAsync(Guid accountId, VaultMoveOutput move, CancellationToken cancellationToken)
    {
        try
        {
            await hub.Clients.Group(SyncHub.AccountGroup(accountId))
                .SendAsync(VaultMoved, new
                {
                    moved = new
                    {
                        kind = move.Kind,
                        address = move.Address,
                        movedAt = move.MovedAt,
                        deviceId = move.DeviceId,
                        deviceName = move.DeviceName
                    }
                }, cancellationToken);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not tell an account's devices its vault was moved ({Failure})",
                exception.GetType().Name);
        }
    }

    public async Task KeysChangedAsync(Guid accountId, int vaultKeyVersion, CancellationToken cancellationToken)
    {
        try
        {
            await hub.Clients.Group(SyncHub.AccountGroup(accountId))
                .SendAsync(KeysChanged, new { vaultKeyVersion }, cancellationToken);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not tell an account's devices its keys were replaced ({Failure})",
                exception.GetType().Name);
        }
    }

    public async Task SubscriptionChangedAsync(Guid accountId, SubscriptionView subscription,
        CancellationToken cancellationToken)
    {
        try
        {
            await hub.Clients.Group(SyncHub.AccountGroup(accountId))
                .SendAsync(SubscriptionChanged, new { subscription }, cancellationToken);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not tell an account's devices its subscription changed ({Failure})",
                exception.GetType().Name);
        }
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
