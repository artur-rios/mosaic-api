namespace ArturRios.Mosaic.Shared.Storage;

/// <summary>
///     Erases the encrypted contents an account keeps in the storage volume (<see cref="IContentStorage" />) when the
///     account is closed (UC-08 step 4, FR-AC-15), once its records are deleted.
/// </summary>
/// <remarks>
///     <para>
///         The records go first, in one database operation, so an account is never left with records whose contents are
///         gone. A content left behind when erasing fails is encrypted, and no record names it any more: the failure is
///         logged, and the closure stands.
///     </para>
///     <para>
///         Contents arrive with sync (UC-15), whose revisions name their storage keys: until then no account stores any,
///         and the server registers <c>NoStoredContentEraser</c>. The closure already calls this interface, so sync
///         replaces only that registration.
///     </para>
/// </remarks>
public interface IAccountContentEraser
{
    /// <summary>Erases every content the account <paramref name="accountId" /> stored.</summary>
    Task EraseAsync(Guid accountId, CancellationToken cancellationToken);
}
