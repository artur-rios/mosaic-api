using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Shared.Devices;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     An account's devices (UC-14 step 1, FR-DV-01, FR-DV-05): every device whose session has not ended, the calling one
///     marked, and the keys removed devices held that are due to be replaced (step 4). Nothing secret is in it: the
///     public keys are the ones every device of the vault checks signatures and seals keys with (NFR-07).
/// </summary>
public class DevicesQueryOutput : QueryOutput
{
    /// <summary>The devices, the earliest signed in first.</summary>
    public List<DeviceOutput> Devices { get; init; } = [];

    /// <summary>The keys due to be replaced; <see langword="null" /> for an agent device, which replaces none.</summary>
    public KeyReplacementOutput? KeyReplacement { get; init; }

    /// <summary>
    ///     The devices off the list that signed an item's current revision, the earliest bound first: their signatures
    ///     still vouch for what they uploaded up to <see cref="RemovedSignerOutput.RemovedAtRevision" /> (UC-15 AF-08).
    /// </summary>
    public List<RemovedSignerOutput> RemovedSigners { get; init; } = [];

    /// <summary>
    ///     The devices of the vault's previous remote, when a device moved it here (UC-55 step 2), by identifier: their
    ///     signatures still vouch for the history entries and comments they signed there, and for no item revision here.
    /// </summary>
    public List<FormerDeviceOutput> FormerDevices { get; init; } = [];
}

/// <summary>A device of the vault's previous remote, as the devices check its signatures (UC-55).</summary>
public class FormerDeviceOutput
{
    /// <summary>Its identifier on the previous remote, which what it signed there names.</summary>
    public Guid Id { get; init; }

    /// <summary><c>Full</c> or <c>Agent</c>.</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>Its name there; <see langword="null" /> when the previous remote no longer listed it.</summary>
    public string? Name { get; init; }

    /// <summary>Its Ed25519 public key, in base64.</summary>
    public string SigningPublicKey { get; init; } = string.Empty;
}

/// <summary>A device whose session ended and that signed revisions still current, as the devices check them.</summary>
public class RemovedSignerOutput
{
    /// <summary>The device's public identifier, which its revisions name.</summary>
    public Guid Id { get; init; }

    /// <summary><c>Full</c> or <c>Agent</c>.</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>Its Ed25519 public key, in base64.</summary>
    public string SigningPublicKey { get; init; } = string.Empty;

    /// <summary>
    ///     The last revision number its signature is accepted for: the account's last one when it was removed, or, for a
    ///     session that ended otherwise (signed out, found ended at renewal), the last current revision it signed.
    /// </summary>
    public long RemovedAtRevision { get; init; }
}

/// <summary>A device of the account as the device list shows it.</summary>
public class DeviceOutput
{
    /// <summary>The device's public identifier.</summary>
    public Guid Id { get; init; }

    public string Name { get; init; } = string.Empty;

    /// <summary><c>Android</c>, <c>Linux</c>, <c>Windows</c> or <c>Web</c>.</summary>
    public string Platform { get; init; } = string.Empty;

    /// <summary><c>App</c> or <c>Cli</c>.</summary>
    public string Client { get; init; } = string.Empty;

    /// <summary><c>Full</c> or <c>Agent</c>.</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>
    ///     An agent device's projects, as the identifiers of the content keys sealed to it, sorted; <see langword="null" />
    ///     for a full device, and for another agent device when an agent device asks.
    /// </summary>
    public List<Guid>? Projects { get; init; }

    public DateTimeOffset SignedInAt { get; init; }

    /// <summary>When the device last renewed its session or connected live, to within a few minutes.</summary>
    public DateTimeOffset LastActiveAt { get; init; }

    /// <summary>Whether it is the device asking.</summary>
    public bool Current { get; init; }

    /// <summary>Its X25519 public key, in base64.</summary>
    public string EncryptionPublicKey { get; init; } = string.Empty;

    /// <summary>Its Ed25519 public key, in base64.</summary>
    public string SigningPublicKey { get; init; } = string.Empty;
}
