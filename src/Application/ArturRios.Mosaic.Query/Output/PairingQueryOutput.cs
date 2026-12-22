using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     A pairing as the device that opened it sees it (UC-11 step 4): its status, now (an unclaimed pairing past its
///     lifetime is <c>Expired</c>), what the new device becomes, and, once a device asked, that device's name, platform,
///     client and public keys, which the User approves and the keys are sealed to.
/// </summary>
public class PairingQueryOutput : QueryOutput
{
    public Guid PairingId { get; init; }

    /// <summary><c>Open</c>, <c>Requested</c>, <c>Approved</c>, <c>Claimed</c>, <c>Declined</c> or <c>Expired</c>.</summary>
    public string Status { get; init; } = string.Empty;

    public string DeviceKind { get; init; } = string.Empty;

    /// <summary>An agent device's projects' content key identifiers; none for a full device.</summary>
    public List<Guid> ContentKeyIds { get; init; } = [];

    public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>The device that asked to pair; none before one did.</summary>
    public PairingRequesterOutput? Requester { get; init; }
}

/// <summary>The device that asked to pair, as it described itself, with its public keys in base64.</summary>
public class PairingRequesterOutput
{
    public string Name { get; init; } = string.Empty;

    public string Platform { get; init; } = string.Empty;

    public string Client { get; init; } = string.Empty;

    public string EncryptionPublicKey { get; init; } = string.Empty;

    public string SigningPublicKey { get; init; } = string.Empty;
}
