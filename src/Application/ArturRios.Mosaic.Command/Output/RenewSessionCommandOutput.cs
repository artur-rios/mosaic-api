using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     A renewed device session (UC-05 step 3, FR-AC-10), in the shape a sign-in answers it: the account, the device, a
///     new access token and a new renewal token. The renewal token is shown this once; the server keeps only its hash,
///     and the one used no longer works.
/// </summary>
public class RenewSessionCommandOutput : CommandOutput
{
    public Guid AccountId { get; init; }

    public Guid DeviceId { get; init; }

    public string AccessToken { get; init; } = string.Empty;

    public DateTimeOffset AccessTokenExpiresAt { get; init; }

    public string RenewalToken { get; init; } = string.Empty;

    public DateTimeOffset RenewalTokenExpiresAt { get; init; }
}
