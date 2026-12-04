using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Pairings;
using ArturRios.Mosaic.Domain.Vault;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     A pairing (System Requirements Document §4.8, UC-11, FR-VK-09, FR-VK-10): opened by an unlocked full device of the
///     account for a new full device or for an agent device and its projects, requested once by the new device with its
///     public keys, approved with the keys sealed to it, and claimed once, which registers the device with its kind and
///     its projects. It closes when the User declines and when its lifetime passes; it is never used twice.
/// </summary>
/// <remarks>
///     The server keeps the hashes of its secret, code and claim token, never the values, and the keys it carries only
///     sealed to the new device, which it cannot open. None of it is logged (NFR-10).
/// </remarks>
public class Pairing : Entity<long>
{
    /// <summary>The most projects an agent device is paired with at once: as many as a vault is created with.</summary>
    public const int MaximumProjects = NewVault.MaximumContentKeys;

    /// <summary>The pairing's public identifier, in its QR code.</summary>
    public Guid PublicId { get; set; }

    public long AccountId { get; set; }

    public Account Account { get; set; } = null!;

    /// <summary>The unlocked full device that opened it, the only one that reads and approves it.</summary>
    public long CreatorDeviceId { get; set; }

    public Device CreatorDevice { get; set; } = null!;

    /// <summary>The SHA-256 of the one-time secret in its QR code (<see cref="PairingTokens" />).</summary>
    public byte[] SecretHash { get; set; } = [];

    /// <summary>The SHA-256 of its 8-character code (<see cref="PairingCodes" />); unique among the pairings in use.</summary>
    public byte[] CodeHash { get; set; } = [];

    /// <summary>The SHA-256 of the claim token handed to the device that requested it; none before a request.</summary>
    public byte[]? ClaimTokenHash { get; set; }

    /// <summary>What the new device becomes.</summary>
    public DeviceKind DeviceKind { get; set; }

    public byte[]? RequesterEncryptionPublicKey { get; set; }

    public byte[]? RequesterSigningPublicKey { get; set; }

    public string? RequesterDeviceName { get; set; }

    public DevicePlatform? RequesterPlatform { get; set; }

    public DeviceClient? RequesterClient { get; set; }

    public PairingStatus Status { get; set; }

    /// <summary>When it was opened plus the configured lifetime.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The keys it hands over: the vault key, or each chosen project's content key.</summary>
    public List<PairingKey> Keys { get; set; } = [];

    /// <summary>
    ///     A new pairing of the account <paramref name="accountId" />, opened by its device <paramref name="creatorDeviceId" />
    ///     for a device of <paramref name="kind" />: a full device receives the vault key, an agent device the content keys
    ///     <paramref name="projectKeys" /> of its projects, from one to <see cref="MaximumProjects" /> of the account's
    ///     project keys that are not retired. Never the personal key: an agent device works only in its projects.
    /// </summary>
    /// <exception cref="ArgumentException">
    ///     A full device is given projects, an agent device none or too many, or a key is not a project key of the account
    ///     in use, or is given twice.
    /// </exception>
    public static Pairing Open(long accountId, long creatorDeviceId, DeviceKind kind, IReadOnlyList<ContentKey> projectKeys,
        byte[] secretHash, byte[] codeHash, DateTimeOffset now, TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(projectKeys);

        List<PairingKey> keys;

        switch (kind)
        {
            case DeviceKind.Full when projectKeys.Count == 0:
                keys = [new PairingKey { Kind = DeviceKeyGrantKind.VaultKey }];
                break;
            case DeviceKind.Agent when projectKeys.Count is > 0 and <= MaximumProjects
                                       && projectKeys.All(key => IsUsableProjectKey(key, accountId))
                                       && projectKeys.Select(key => key.Id).Distinct().Count() == projectKeys.Count:
                keys =
                [
                    .. projectKeys.Select(key => new PairingKey
                    {
                        Kind = DeviceKeyGrantKind.ContentKey, ContentKeyId = key.Id, ContentKeyPublicId = key.PublicId
                    })
                ];
                break;
            default:
                throw new ArgumentException(
                    "A full device is paired without projects, and an agent device with at least one project key of the account.",
                    nameof(projectKeys));
        }

        return new Pairing
        {
            PublicId = Guid.NewGuid(),
            AccountId = accountId,
            CreatorDeviceId = creatorDeviceId,
            SecretHash = secretHash,
            CodeHash = codeHash,
            DeviceKind = kind,
            Status = PairingStatus.Open,
            ExpiresAt = now + lifetime,
            Keys = keys
        };
    }

    private static bool IsUsableProjectKey(ContentKey key, long accountId) =>
        key.AccountId == accountId && key.Kind == ContentKeyKind.Project && key.RetiredAt is null;

    /// <summary>
    ///     Its status at <paramref name="now" />: a pairing not claimed or declined by the time it expires is
    ///     <see cref="PairingStatus.Expired" />, whatever was last stored.
    /// </summary>
    public PairingStatus StatusAt(DateTimeOffset now) =>
        Status is PairingStatus.Open or PairingStatus.Requested or PairingStatus.Approved && now >= ExpiresAt
            ? PairingStatus.Expired
            : Status;

    /// <summary>Whether it is finished at <paramref name="now" />: claimed, declined or expired.</summary>
    public bool IsFinishedAt(DateTimeOffset now) =>
        StatusAt(now) is PairingStatus.Claimed or PairingStatus.Declined or PairingStatus.Expired;

    /// <summary>
    ///     The new device asks to pair (UC-11 step 3) with its name, platform, client and public keys, and is handed the
    ///     claim token whose hash is <paramref name="claimTokenHash" />. Its kind is the pairing's, whatever it says.
    /// </summary>
    /// <exception cref="InvalidOperationException">The pairing is not open at <paramref name="now" /> (AF-01, AF-04).</exception>
    /// <exception cref="ArgumentException">
    ///     The device is not one the server registers: a name too long, a public key of the wrong length, or an app
    ///     asking to be an agent device.
    /// </exception>
    public void Request(DeviceRegistration requester, byte[] claimTokenHash, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(requester);

        if (StatusAt(now) != PairingStatus.Open)
        {
            throw new InvalidOperationException("Only an open pairing can be requested.");
        }

        if (requester.Name?.Trim().Length > DeviceRegistration.MaximumNameLength
            || requester.EncryptionPublicKey.Length != DeviceRegistration.PublicKeyLength
            || requester.SigningPublicKey.Length != DeviceRegistration.PublicKeyLength)
        {
            throw new ArgumentException("The requesting device is not one the server registers.", nameof(requester));
        }

        if (DeviceKind == DeviceKind.Agent && requester.Client != DeviceClient.Cli)
        {
            throw new ArgumentException("Only the CLI can be an agent device.", nameof(requester));
        }

        RequesterDeviceName = string.IsNullOrWhiteSpace(requester.Name) ? null : requester.Name.Trim();
        RequesterPlatform = requester.Platform;
        RequesterClient = requester.Client;
        RequesterEncryptionPublicKey = requester.EncryptionPublicKey;
        RequesterSigningPublicKey = requester.SigningPublicKey;
        ClaimTokenHash = claimTokenHash;
        Status = PairingStatus.Requested;
    }

    /// <summary>
    ///     The User approves on the device that opened it (UC-11 steps 4–5), sending <paramref name="sealedKeys" />: exactly
    ///     the keys the pairing hands over, each sealed to the new device.
    /// </summary>
    /// <exception cref="InvalidOperationException">No device has requested it, or it is finished.</exception>
    /// <exception cref="ArgumentException">The sealed keys are not exactly the pairing's, or one is not a sealed key's size.</exception>
    public void Approve(IReadOnlyList<SealedKey> sealedKeys, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sealedKeys);

        if (StatusAt(now) != PairingStatus.Requested)
        {
            throw new InvalidOperationException("Only a requested pairing can be approved.");
        }

        if (!MatchesKeys(sealedKeys))
        {
            throw new ArgumentException("The sealed keys are not the pairing's.", nameof(sealedKeys));
        }

        foreach (var key in Keys)
        {
            key.SealedKey = sealedKeys.Single(sealedKey => sealedKey.ContentKeyId == key.ContentKeyPublicId).Sealed;
        }

        Status = PairingStatus.Approved;
    }

    /// <summary>Whether <paramref name="sealedKeys" /> are exactly the pairing's keys, each once and of a sealed key's size.</summary>
    public bool MatchesKeys(IReadOnlyList<SealedKey> sealedKeys)
    {
        ArgumentNullException.ThrowIfNull(sealedKeys);

        var expected = Keys.Select(key => key.Kind == DeviceKeyGrantKind.VaultKey ? null : key.ContentKeyPublicId)
            .ToHashSet();

        return sealedKeys.Count == Keys.Count
               && sealedKeys.All(key => key.IsWithinBounds)
               && sealedKeys.Select(key => key.ContentKeyId).ToHashSet().SetEquals(expected)
               && expected.Count == Keys.Count;
    }

    /// <summary>
    ///     The User declines on the device that opened it, or closes it before any device asked (UC-11 AF-03): it can no
    ///     longer be used, and the new device is told it was declined.
    /// </summary>
    /// <exception cref="InvalidOperationException">It was approved, claimed, declined or has expired.</exception>
    public void Decline(DateTimeOffset now)
    {
        if (StatusAt(now) is not (PairingStatus.Open or PairingStatus.Requested))
        {
            throw new InvalidOperationException("Only an open or requested pairing can be declined.");
        }

        Status = PairingStatus.Declined;
    }

    /// <summary>
    ///     The new device claims the approved pairing (UC-11 step 6): the account <paramref name="account" />, which the
    ///     pairing belongs to, registers it with its name, platform, client, public keys and the pairing's kind, opens its
    ///     device session (FR-AC-09), and grants it each sealed key: an agent device's projects are those keys (FR-DV-05).
    ///     The pairing is used, and its sealed keys now live in the grants only.
    /// </summary>
    /// <exception cref="InvalidOperationException">The pairing is not approved at <paramref name="now" />.</exception>
    /// <exception cref="ArgumentException"><paramref name="account" /> is not the pairing's.</exception>
    public Device Claim(Account account, RenewalGrant renewal, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(renewal);

        if (StatusAt(now) != PairingStatus.Approved)
        {
            throw new InvalidOperationException("Only an approved pairing can be claimed.");
        }

        if (account.Id != AccountId)
        {
            throw new ArgumentException("The pairing belongs to another account.", nameof(account));
        }

        var registration = new DeviceRegistration(RequesterDeviceName, RequesterPlatform!.Value,
            RequesterClient!.Value, DeviceKind, RequesterEncryptionPublicKey!, RequesterSigningPublicKey!);
        var device = account.SignInDevice(registration, renewal, now);

        foreach (var key in Keys)
        {
            device.KeyGrants.Add(new DeviceKeyGrant
            {
                Device = device,
                Kind = key.Kind,
                ContentKeyId = key.ContentKeyId,
                SealedKey = key.SealedKey!
            });
            key.SealedKey = null;
        }

        ClaimTokenHash = null;
        Status = PairingStatus.Claimed;

        return device;
    }
}
