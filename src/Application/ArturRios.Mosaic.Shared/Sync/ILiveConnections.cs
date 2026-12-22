using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Moving;

namespace ArturRios.Mosaic.Shared.Sync;

/// <summary>
///     The devices' live connections to the sync hub (System Requirements Document §5.8), as the commands reach them.
/// </summary>
public interface ILiveConnections
{
    /// <summary>
    ///     Closes the live connections of every device of the account <paramref name="accountId" /> (UC-08 step 4): each
    ///     is told <c>DeviceSignedOut</c> (FR-DV-03), then closed. A device that reconnects is refused, its session being
    ///     gone. Never fails: a connection that cannot be told or closed is left to the refusal of its next request.
    /// </summary>
    Task CloseAccountAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>
    ///     Tells the device <paramref name="deviceId" />, which opened the pairing <paramref name="pairingId" />, that a new
    ///     device asked to pair (UC-11 step 4): <c>PairingRequested</c> (FR-VK-10), so it reads the request at once. Never
    ///     fails: a device that is not connected reads it when it next asks.
    /// </summary>
    Task PairingRequestedAsync(Guid deviceId, Guid pairingId, CancellationToken cancellationToken);

    /// <summary>
    ///     Signs the device <paramref name="deviceId" /> of the account <paramref name="accountId" /> out of its live
    ///     connections (UC-14 step 3): each is told <c>DeviceSignedOut</c> (FR-DV-03), then closed. A connection that
    ///     reconnects is refused, its session having ended. Never fails: a connection that cannot be told or closed is
    ///     left to the refusal of its next request.
    /// </summary>
    Task SignOutDeviceAsync(Guid accountId, Guid deviceId, CancellationToken cancellationToken);

    /// <summary>
    ///     Tells the devices that may receive it that an item has a new revision (UC-15 step 3, FR-SY-10, FR-SY-22):
    ///     <c>ItemsChanged</c>, with the item's identifier and revision number only, to every full device of the account
    ///     <paramref name="accountId" /> but the uploading one, <paramref name="uploaderId" />, and to the agent devices
    ///     <paramref name="agentDeviceIds" />, which hold the item's content key. Never fails: a device that is not told
    ///     fetches the change feed at its next connection (FR-SY-11).
    /// </summary>
    Task ItemsChangedAsync(Guid accountId, Guid uploaderId, ItemChange change, IReadOnlyCollection<Guid> agentDeviceIds,
        CancellationToken cancellationToken);

    /// <summary>
    ///     Tells every device of the account <paramref name="accountId" /> that its vault was moved (UC-55 step 5):
    ///     <c>VaultMoved</c>, with where to, so a device online stops syncing here at once rather than at its next sync.
    ///     Never fails: a device that is not told finds the move at its next sync.
    /// </summary>
    Task VaultMovedAsync(Guid accountId, VaultMoveOutput move, CancellationToken cancellationToken);

    /// <summary>
    ///     Tells every device of the account <paramref name="accountId" /> that its keys were replaced (UC-59 step 6):
    ///     <c>KeysChanged</c>, with the new vault key version, so a device online fetches its sealed keys and the new
    ///     content keys at once. Never fails: a device that is not told finds the new keys at its next sync.
    /// </summary>
    Task KeysChangedAsync(Guid accountId, int vaultKeyVersion, CancellationToken cancellationToken);

    /// <summary>
    ///     Tells every device of the account <paramref name="accountId" /> that its subscription changed (UC-75 step 4):
    ///     <c>SubscriptionChanged</c>, with the subscription as <paramref name="subscription" /> shows it, so the app shows
    ///     the plan and starts or stops syncing at once (UC-72 step 5). Never fails: a device that is not told reads the
    ///     subscription when it next asks.
    /// </summary>
    Task SubscriptionChangedAsync(Guid accountId, SubscriptionView subscription, CancellationToken cancellationToken);
}

/// <summary>An item's new revision, as <c>ItemsChanged</c> announces it: its identifier and number, nothing more.</summary>
public sealed record ItemChange(Guid Id, long Revision);
