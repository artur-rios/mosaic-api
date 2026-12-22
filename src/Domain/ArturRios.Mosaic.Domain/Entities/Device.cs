using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     A device of an account (System Requirements Document §4.5, FR-DV-05): its name, platform, client and kind,
///     and the public halves of its keys. Made by <see cref="Account.SignInDevice" />.
/// </summary>
public class Device : Entity<long>
{
    /// <summary>The device's public identifier, named in history entries and signatures.</summary>
    public Guid PublicId { get; set; }

    public long AccountId { get; set; }

    public Account Account { get; set; } = null!;

    public string Name { get; set; } = string.Empty;

    public DevicePlatform Platform { get; set; }

    public DeviceClient Client { get; set; }

    public DeviceKind Kind { get; set; }

    /// <summary>The device's X25519 public key, to which keys are sealed.</summary>
    public byte[] EncryptionPublicKey { get; set; } = [];

    /// <summary>The device's Ed25519 public key, which checks the signatures of its changes.</summary>
    public byte[] SigningPublicKey { get; set; } = [];

    public DateTimeOffset SignedInAt { get; set; }

    /// <summary>Updated on renewal and on sync.</summary>
    public DateTimeOffset LastActiveAt { get; set; }

    /// <summary>
    ///     The last number of the account's revision sequence taken when the device was removed (UC-14 step 3, UC-15
    ///     AF-08): the other devices still accept the revisions it signed up to it, and reject any numbered after it.
    ///     <see langword="null" /> while the device has not been removed.
    /// </summary>
    /// <remarks>
    ///     It is read from <see cref="Account.NextRevision" /> in the removal's own transaction, so every revision numbered
    ///     at or below it was saved before the removal: a revision is numbered and saved together with the account's
    ///     next number. An upload that races the removal and is saved after it is numbered above it.
    /// </remarks>
    public long? RemovedAtRevision { get; set; }

    /// <summary>The device's one session (§4.6).</summary>
    public DeviceSession Session { get; set; } = null!;

    /// <summary>
    ///     The keys sealed to it (§4.4): the vault key for a full device paired from another one, or an agent device's
    ///     projects' content keys, which are its projects (FR-DV-05).
    /// </summary>
    public List<DeviceKeyGrant> KeyGrants { get; set; } = [];

    /// <summary>
    ///     Removes the device from its account (UC-14 step 3, FR-DV-02): ends its session at <paramref name="now" />,
    ///     revokes the keys sealed to it, and records on the account the keys it held as due to be replaced (step 4,
    ///     FR-VK-19, FR-VK-20): for a full device the vault key, when <paramref name="vaultExists" />, and each of
    ///     <paramref name="liveKeys" />, the account's content keys kept now, every one of which it could open; for an
    ///     agent device each of its projects' content keys. A key made after the removal was never the removed device's,
    ///     and is not due (UC-59: it is wrapped by the new vault key, not replaced). A key already due is not recorded
    ///     twice, and keeps the date it first became due. The last revision number the account took is recorded
    ///     as <see cref="RemovedAtRevision" />, which bounds the revisions it signed that the other devices still accept.
    /// </summary>
    /// <returns>
    ///     Whether the session was live: <see langword="false" /> when it had already ended (signed out, removed before,
    ///     or found ended at renewal), in which case nothing changes.
    /// </returns>
    /// <remarks>The device's row stays, so its public key still checks the signatures of what it uploaded.</remarks>
    public bool Remove(DateTimeOffset now, bool vaultExists, IEnumerable<ContentKey>? liveKeys = null)
    {
        if (Session.IsEnded)
        {
            return false;
        }

        Session.End(now);
        RemovedAtRevision = Account.NextRevision - 1;

        var due = Account.PendingKeyReplacements;

        if (Kind == DeviceKind.Full)
        {
            if (vaultExists && !due.Any(x => x.IsVaultKey))
            {
                due.Add(new PendingKeyReplacement { Account = Account, AccountId = AccountId, DueSince = now });
            }

            foreach (var key in (liveKeys ?? []).Where(x => x.IsLive))
            {
                Due(due, key, now);
            }
        }
        else
        {
            foreach (var grant in KeyGrants.Where(x => x.Kind == DeviceKeyGrantKind.ContentKey))
            {
                if (!due.Any(x => x.ContentKeyId == grant.ContentKeyId))
                {
                    due.Add(new PendingKeyReplacement
                    {
                        Account = Account,
                        AccountId = AccountId,
                        ContentKeyId = grant.ContentKeyId,
                        ContentKey = grant.ContentKey,
                        DueSince = now
                    });
                }
            }
        }

        KeyGrants.Clear();

        return true;
    }

    /// <summary>Records <paramref name="key" /> as due, unless it is already.</summary>
    private void Due(List<PendingKeyReplacement> due, ContentKey key, DateTimeOffset now)
    {
        if (due.Any(x => (key.Id != 0 && x.ContentKeyId == key.Id) || ReferenceEquals(x.ContentKey, key)))
        {
            return;
        }

        due.Add(new PendingKeyReplacement
        {
            Account = Account,
            AccountId = AccountId,
            ContentKeyId = key.Id,
            ContentKey = key,
            DueSince = now
        });
    }
}
