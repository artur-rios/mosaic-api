namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>
///     Deletes the vault of an account whose subscription ended once its retention is over (UC-76 step 3, FR-BL-09): its
///     items with their revisions, its content keys with every key sealed to a device, its envelopes, its pairings and a
///     key replacement's claim, then its stored contents. The account stays, with its identity link, its devices and their
///     sessions, the devices of a remote it was moved from and the record of a move away; its stored total drops to
///     nothing and it keeps when the vault was deleted, which tells its devices from an account that never had a vault.
/// </summary>
/// <remarks>
///     <para>
///         <b>Checked again.</b> Inside the transaction the account's deletion date must have passed and its subscription
///         must accept no uploads: a new subscription saved first clears the date or goes live, and the vault stays. The
///         subscription is saved with the deletion under its concurrency token, so one saved meanwhile rolls the deletion
///         back, and the account under its own.
///     </para>
///     <para>
///         <b>Contents after the records</b>, as an account's closure erases them (UC-08, <c>IAccountContentEraser</c>):
///         no record is ever left naming a content that is gone. A failed erase is tried again on the next runs while the
///         subscription is still ended, when no upload can be writing a content; what a new subscription finds left is
///         encrypted and named by no record.
///     </para>
///     <para>Nothing of the account is logged (NFR-10): the job logs counts.</para>
/// </remarks>
public interface IEndedVaultDeleter
{
    /// <summary>Deletes the vault of the account <paramref name="accountId" /> if it is due; never throws for a refusal.</summary>
    Task<VaultDeletionOutcome> DeleteAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>
    ///     Erases what a deletion left in the storage volume of the account <paramref name="accountId" />, while its vault is
    ///     deleted and its subscription still ended. Answers whether there is nothing left to erase.
    /// </summary>
    Task<bool> EraseLeftContentsAsync(Guid accountId, CancellationToken cancellationToken);
}

/// <summary>What became of a vault due to be deleted.</summary>
public enum VaultDeletionOutcome
{
    /// <summary>The vault's records and stored contents are deleted.</summary>
    Deleted,

    /// <summary>The records are deleted; the stored contents could not be erased now and are tried again.</summary>
    ContentsLeft,

    /// <summary>Not due: no date, a date to come, or a subscription live again. Nothing changed.</summary>
    NotDue,

    /// <summary>It could not be deleted now: nothing changed, and the next run tries again.</summary>
    Unavailable
}
