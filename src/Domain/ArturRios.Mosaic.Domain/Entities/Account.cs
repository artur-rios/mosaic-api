using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sync;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     A Mosaic account (System Requirements Document §4.2): linked to one Heimdall identity, created the first time
///     that identity signs in (FR-AC-08), and owning the devices, the vault and the items.
/// </summary>
public class Account : Entity<long>
{
    /// <summary>The longest name kept: Heimdall's own limit for a person's name.</summary>
    public const int MaximumNameLength = 200;

    /// <summary>The longest email kept: Heimdall's own limit for an address.</summary>
    public const int MaximumEmailLength = 256;

    /// <summary>
    ///     The account's public identifier, the checkout's reference. With <see cref="Email" />, when Heimdall verified it,
    ///     the only account data passed to the payment provider (FR-BL-03).
    /// </summary>
    public Guid PublicId { get; set; }

    /// <summary>Heimdall's public identifier of the identity the account belongs to. Unique.</summary>
    public Guid HeimdallIdentityId { get; set; }

    /// <summary>
    ///     The identity's name, copied from Heimdall at each sign-in (FR-AC-14), so the account screen can show it while
    ///     Mosaic holds no Heimdall token. Personal data: never logged, returned only to the account's own full devices,
    ///     deleted with the account. <see langword="null" /> until a sign-in has read it.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>The identity's email, copied from Heimdall at each sign-in, as <see cref="Name" /> is.</summary>
    public string? Email { get; set; }

    /// <summary>
    ///     Whether Heimdall had verified <see cref="Email" /> when it was copied. Only a verified email is given to a
    ///     checkout, which joins a customer the provider already knows by it without asking them to prove it (FR-BL-03).
    /// </summary>
    public bool EmailVerified { get; set; }

    /// <summary>The next revision number of the account's items.</summary>
    public long NextRevision { get; set; } = 1;

    /// <summary>The total size of the account's current revisions.</summary>
    public long StoredBytes { get; set; }

    /// <summary>When the server deletes the vault, while a subscription has ended (FR-BL-09).</summary>
    public DateTimeOffset? VaultDeletesAt { get; set; }

    /// <summary>
    ///     When the daily job deleted the vault after its subscription ended (UC-76 step 3); cleared when a device uploads
    ///     the vault again (POST /api/vault). It tells a vault the server deleted from one the account never had.
    /// </summary>
    public DateTimeOffset? VaultDeletedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public List<Device> Devices { get; set; } = [];

    /// <summary>The vault's two envelopes, once a device has created the vault (UC-09); none before.</summary>
    public List<VaultEnvelope> VaultEnvelopes { get; set; } = [];

    /// <summary>The vault's content keys, each wrapped by the vault key (FR-VK-15).</summary>
    public List<ContentKey> ContentKeys { get; set; } = [];

    /// <summary>The pairings its devices opened (UC-11), each used once.</summary>
    public List<Pairing> Pairings { get; set; } = [];

    /// <summary>
    ///     The keys removed devices held that are due to be replaced (UC-14 step 4): recorded at each removal, replaced
    ///     and cleared by the key replacement (UC-59).
    /// </summary>
    public List<PendingKeyReplacement> PendingKeyReplacements { get; set; } = [];

    /// <summary>The key replacement under way (UC-59): the device that claimed it; <see langword="null" /> while none is.</summary>
    public KeyReplacementClaim? KeyReplacementClaim { get; set; }

    /// <summary>The vault's items, each with its current revision only (UC-15, FR-SY-12).</summary>
    public List<Item> Items { get; set; } = [];

    /// <summary>
    ///     The devices of the vault's previous remote, stored with the vault when a device moved it here (UC-55 step 2),
    ///     whose signatures on history entries and comments the devices still check.
    /// </summary>
    public List<FormerDevice> FormerDevices { get; set; } = [];

    /// <summary>Where a device moved the vault from here (UC-55 step 4); <see langword="null" /> while it was not moved.</summary>
    public VaultMove? VaultMove { get; set; }

    /// <summary>The account's subscription on the hosted server (UC-72 to UC-77); <see langword="null" /> while it has none.</summary>
    public Subscription? Subscription { get; set; }

    /// <summary>A new account for the Heimdall identity <paramref name="heimdallIdentityId" /> (FR-AC-08).</summary>
    public static Account Open(Guid heimdallIdentityId, DateTimeOffset now) => new()
    {
        PublicId = Guid.NewGuid(),
        HeimdallIdentityId = heimdallIdentityId,
        CreatedAt = now
    };

    /// <summary>
    ///     Replaces the copy of the identity's name and email with the ones Heimdall holds now (UC-07, FR-AC-14), trimmed,
    ///     and whether Heimdall verified that email; a blank value is kept as none, and no email is no verified one.
    /// </summary>
    /// <exception cref="ArgumentException">
    ///     The name is longer than <see cref="MaximumNameLength" /> or the email than <see cref="MaximumEmailLength" />;
    ///     the account is left as it was.
    /// </exception>
    public void RefreshIdentity(string? name, string? email, bool emailVerified)
    {
        var trimmedName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        var trimmedEmail = string.IsNullOrWhiteSpace(email) ? null : email.Trim();

        if (trimmedName?.Length > MaximumNameLength)
        {
            throw new ArgumentException($"A name has at most {MaximumNameLength} characters.", nameof(name));
        }

        if (trimmedEmail?.Length > MaximumEmailLength)
        {
            throw new ArgumentException($"An email has at most {MaximumEmailLength} characters.", nameof(email));
        }

        Name = trimmedName;
        Email = trimmedEmail;
        EmailVerified = emailVerified && trimmedEmail is not null;
    }

    /// <summary>
    ///     Registers a device of the account with its name, platform and public keys, and opens its device session
    ///     (FR-AC-09).
    /// </summary>
    /// <exception cref="ArgumentException">
    ///     The name is longer than <see cref="DeviceRegistration.MaximumNameLength" />, a public key is not
    ///     <see cref="DeviceRegistration.PublicKeyLength" /> bytes long, or an app device asks to be an agent.
    /// </exception>
    public Device SignInDevice(DeviceRegistration registration, RenewalGrant renewal, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(renewal);

        var name = string.IsNullOrWhiteSpace(registration.Name) ? registration.Platform.ToString() : registration.Name.Trim();

        if (name.Length > DeviceRegistration.MaximumNameLength)
        {
            throw new ArgumentException(
                $"A device's name has at most {DeviceRegistration.MaximumNameLength} characters.", nameof(registration));
        }

        if (registration.EncryptionPublicKey.Length != DeviceRegistration.PublicKeyLength
            || registration.SigningPublicKey.Length != DeviceRegistration.PublicKeyLength)
        {
            throw new ArgumentException(
                $"A device's public keys are {DeviceRegistration.PublicKeyLength} bytes long.", nameof(registration));
        }

        if (registration.Kind == DeviceKind.Agent && registration.Client != DeviceClient.Cli)
        {
            throw new ArgumentException("Only the CLI can be an agent device.", nameof(registration));
        }

        var device = new Device
        {
            PublicId = Guid.NewGuid(),
            Account = this,
            AccountId = Id,
            Name = name,
            Platform = registration.Platform,
            Client = registration.Client,
            Kind = registration.Kind,
            EncryptionPublicKey = registration.EncryptionPublicKey,
            SigningPublicKey = registration.SigningPublicKey,
            SignedInAt = now,
            LastActiveAt = now
        };

        device.Session = new DeviceSession
        {
            Device = device,
            RenewalTokenHash = renewal.TokenHash,
            RenewalExpiresAt = renewal.ExpiresAt
        };

        Devices.Add(device);

        return device;
    }

    /// <summary>
    ///     Stores <paramref name="revision" /> as the current revision of <paramref name="current" />, or of a new item when
    ///     it is <see langword="null" /> (UC-15 step 3, FR-SY-01, FR-SY-09, FR-SY-12): the revision takes the account's next
    ///     number, replaces the item's previous one, and the account's stored total follows the item's new size.
    /// </summary>
    /// <remarks>
    ///     The caller has checked the device's rights and the limits; the numbers are kept in order by saving the account
    ///     with its <see cref="NextRevision" /> as a concurrency token, so two uploads of one account never take the same
    ///     number, and each is saved before the next one is numbered.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    ///     The revision is not based on the item's current revision (<see cref="ItemRevisions.IsCurrentBase" />), or the item
    ///     is deleted permanently: nothing changes.
    /// </exception>
    public StoredRevision StoreRevision(Item? current, NewRevision revision, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(revision);

        if (current?.DeletedAt is not null)
        {
            throw new InvalidOperationException("The item is deleted permanently.");
        }

        if (!ItemRevisions.IsCurrentBase(current, revision.BaseRevision))
        {
            throw new InvalidOperationException("The revision is not based on the item's current revision.");
        }

        var number = NextRevision;
        NextRevision++;
        StoredBytes += revision.Size - (current?.Size ?? 0);

        var item = current ?? new Item { PublicId = revision.ItemId, Account = this, AccountId = Id };
        var replaced = current?.Revision.StorageKey;

        item.ContentKey = revision.ContentKey;
        item.ContentKeyId = revision.ContentKey.Id;
        item.CurrentRevision = number;
        item.Size = revision.Size;
        item.TrashedAt = revision.TrashedAt;
        item.UpdatedAt = now;

        var stored = current?.Revision ?? new Revision { Item = item };
        stored.Number = number;
        stored.BaseRevision = revision.BaseRevision;
        stored.StorageKey = revision.StorageKey;
        stored.Device = revision.Device;
        stored.DeviceId = revision.Device.Id;
        stored.Signature = revision.Signature;
        stored.CreatedAt = now;
        item.Revision = stored;

        if (current is null)
        {
            Items.Add(item);
        }

        return new StoredRevision(item, number, replaced);
    }

    /// <summary>
    ///     Deletes <paramref name="item" />, in the Trash, permanently (UC-52 step 2, UC-53 step 2, FR-TR-04): its revision
    ///     goes and the account's stored total drops by its size; what stays is a tombstone that takes the account's next
    ///     revision number, so the change feed tells every device it is gone (FR-SY-09).
    /// </summary>
    /// <remarks>
    ///     The caller erases the content <see cref="DeletedItem.StorageKey" /> names and saves the item, the account's
    ///     <see cref="NextRevision" /> keeping the numbers in order as for <see cref="StoreRevision" />.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    ///     <see cref="PermanentDeletion.Check" /> refuses it: it is deleted already, or not in the Trash. Nothing changes.
    /// </exception>
    public DeletedItem DeleteItem(Item item, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (PermanentDeletion.Check(item) != DeletionRefusal.None)
        {
            throw new InvalidOperationException("Only an item in the Trash is deleted permanently.");
        }

        var number = NextRevision;
        NextRevision++;
        StoredBytes -= item.Size;

        var storageKey = item.Revision.StorageKey;

        item.CurrentRevision = number;
        item.Size = 0;
        item.TrashedAt = null;
        item.DeletedAt = now;
        item.UpdatedAt = now;
        item.Revision = null!;

        return new DeletedItem(item, number, storageKey);
    }
}
