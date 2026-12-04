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
}
