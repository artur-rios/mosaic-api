using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     A Mosaic account (System Requirements Document §4.2): linked to one Heimdall identity, created the first time
///     that identity signs in (FR-AC-08), and owning the devices, the vault and the items.
/// </summary>
public class Account : Entity<long>
{
    /// <summary>The account's public identifier; the only account data ever passed to Paddle.</summary>
    public Guid PublicId { get; set; }

    /// <summary>Heimdall's public identifier of the identity the account belongs to. Unique.</summary>
    public Guid HeimdallIdentityId { get; set; }

    /// <summary>The next revision number of the account's items.</summary>
    public long NextRevision { get; set; } = 1;

    /// <summary>The total size of the account's current revisions.</summary>
    public long StoredBytes { get; set; }

    /// <summary>When the server deletes the vault, while a subscription has ended (FR-BL-09).</summary>
    public DateTimeOffset? VaultDeletesAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public List<Device> Devices { get; set; } = [];

    /// <summary>A new account for the Heimdall identity <paramref name="heimdallIdentityId" /> (FR-AC-08).</summary>
    public static Account Open(Guid heimdallIdentityId, DateTimeOffset now) => new()
    {
        PublicId = Guid.NewGuid(),
        HeimdallIdentityId = heimdallIdentityId,
        CreatedAt = now
    };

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
}
