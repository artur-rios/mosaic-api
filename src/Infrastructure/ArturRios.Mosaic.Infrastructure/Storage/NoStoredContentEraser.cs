using ArturRios.Mosaic.Shared.Storage;

namespace ArturRios.Mosaic.Infrastructure.Storage;

/// <summary>
///     The erasure of a closed account's stored contents (UC-08 step 4, FR-AC-15) as it stands today: <b>there is
///     nothing to erase</b>. Contents arrive with sync (UC-15), whose revisions name their storage keys; until then no
///     account stores any in the volume.
/// </summary>
/// <remarks>
///     When revisions store contents, an eraser that removes the account's contents from <c>IContentStorage</c> replaces
///     this class's registration (<c>IAccountContentEraser</c>); the closure already calls it once the records are gone.
/// </remarks>
public sealed class NoStoredContentEraser : IAccountContentEraser
{
    public Task EraseAsync(Guid accountId, CancellationToken cancellationToken) => Task.CompletedTask;
}
