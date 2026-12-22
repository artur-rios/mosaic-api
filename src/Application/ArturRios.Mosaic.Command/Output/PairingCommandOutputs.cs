using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     A pairing opened (UC-11 step 2): what the device that opened it shows, the QR code's identifier and secret and the
///     code, each handed out this once; the server keeps only their hashes.
/// </summary>
public class OpenPairingCommandOutput : CommandOutput
{
    public Guid PairingId { get; init; }

    /// <summary>The one-time secret the QR code carries beside <see cref="PairingId" />.</summary>
    public string Secret { get; init; } = string.Empty;

    /// <summary>The 8-character code, without a separator.</summary>
    public string Code { get; init; } = string.Empty;

    public string DeviceKind { get; init; } = string.Empty;

    /// <summary>An agent device's projects' content key identifiers; none for a full device.</summary>
    public List<Guid> ContentKeyIds { get; init; } = [];

    public DateTimeOffset ExpiresAt { get; init; }
}

/// <summary>
///     A pairing requested (UC-11 step 3): the claim token the new device claims it with, handed out this once, and what it
///     becomes.
/// </summary>
public class RequestPairingCommandOutput : CommandOutput
{
    public Guid PairingId { get; init; }

    public string ClaimToken { get; init; } = string.Empty;

    public string DeviceKind { get; init; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; init; }
}

/// <summary>The User's answer recorded (UC-11 step 5, AF-03): the pairing's status now.</summary>
public class ApprovePairingCommandOutput : CommandOutput
{
    public string Status { get; init; } = string.Empty;
}

/// <summary>
///     A claim's answer (UC-11 step 6): the status while the User has not decided; once approved, the new device's
///     session (FR-AC-09), its kind and the keys sealed to it. The renewal token is shown this once.
/// </summary>
public class ClaimPairingCommandOutput : CommandOutput
{
    public string Status { get; init; } = string.Empty;

    public Guid? AccountId { get; init; }

    public Guid? DeviceId { get; init; }

    public string? DeviceKind { get; init; }

    public string? AccessToken { get; init; }

    public DateTimeOffset? AccessTokenExpiresAt { get; init; }

    public string? RenewalToken { get; init; }

    public DateTimeOffset? RenewalTokenExpiresAt { get; init; }

    public List<SealedKeyOutput> SealedKeys { get; init; } = [];
}

/// <summary>A key sealed to the calling device: the vault key, or a project's content key, as a sealed box in base64.</summary>
public class SealedKeyOutput
{
    /// <summary><c>VaultKey</c> or <c>ContentKey</c>.</summary>
    public string Kind { get; init; } = string.Empty;

    public Guid? ContentKeyId { get; init; }

    public string SealedKey { get; init; } = string.Empty;
}
