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
}
