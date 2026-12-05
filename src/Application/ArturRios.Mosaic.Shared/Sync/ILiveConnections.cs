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
}
