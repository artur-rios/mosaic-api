using ArturRios.Mosaic.Shared.Storage;

namespace ArturRios.Mosaic.Infrastructure.Storage;

/// <summary>
///     Erases a closed account's stored contents (UC-08 step 4, FR-AC-15): every item content its devices uploaded, which
///     sync (UC-15) stores under <see cref="PrefixOf" /> the account.
/// </summary>
/// <remarks>The closure calls it once the account's records are gone, so no revision names a content it erases.</remarks>
public sealed class VolumeAccountContentEraser(IContentStorage storage) : IAccountContentEraser
{
    /// <summary>The storage key every item content of the account <paramref name="accountId" /> lies under.</summary>
    public static string PrefixOf(Guid accountId) => $"items/{accountId:N}";

    public Task EraseAsync(Guid accountId, CancellationToken cancellationToken) =>
        storage.DeleteAllAsync(PrefixOf(accountId), cancellationToken);
}
