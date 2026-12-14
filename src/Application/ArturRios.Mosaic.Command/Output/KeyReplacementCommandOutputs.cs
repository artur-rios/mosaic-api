using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>Who holds the vault's key replacement (UC-59), and until when.</summary>
public class ClaimKeyReplacementCommandOutput : CommandOutput
{
    /// <summary>The device holding it; <see langword="null" /> once released.</summary>
    public Guid? DeviceId { get; init; }

    public string? DeviceName { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary>The vault key replaced (UC-59 step 2): its new version.</summary>
public class ReplaceVaultKeyCommandOutput : CommandOutput
{
    public int VaultKeyVersion { get; init; }
}

/// <summary>Keys sealed to a device (UC-59 step 3): how many it holds from this request.</summary>
public class SealKeysCommandOutput : CommandOutput
{
    public Guid DeviceId { get; init; }

    public int Sealed { get; init; }
}

/// <summary>A content key retired (UC-59 step 5).</summary>
public class RetireContentKeyCommandOutput : CommandOutput
{
    public Guid Id { get; init; }

    /// <summary>False when it was retired already, by an earlier try.</summary>
    public bool Retired { get; init; }
}
