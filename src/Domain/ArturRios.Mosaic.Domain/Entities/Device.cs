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
    ///     FR-VK-19, FR-VK-20): for a full device the vault key, which stands for every key of the vault, when
    ///     <paramref name="vaultExists" />; for an agent device each of its projects' content keys. A key already due is not
    ///     recorded twice, and keeps the date it first became due.
    /// </summary>
    /// <returns>
    ///     Whether the session was live: <see langword="false" /> when it had already ended (signed out, removed before,
    ///     or found ended at renewal), in which case nothing changes.
    /// </returns>
    /// <remarks>The device's row stays, so its public key still checks the signatures of what it uploaded.</remarks>
    public bool Remove(DateTimeOffset now, bool vaultExists)
    {
        if (Session.IsEnded)
        {
            return false;
        }

        Session.End(now);

        var due = Account.PendingKeyReplacements;

        if (Kind == DeviceKind.Full)
        {
            if (vaultExists && !due.Any(x => x.IsVaultKey))
            {
                due.Add(new PendingKeyReplacement { Account = Account, AccountId = AccountId, DueSince = now });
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
}
