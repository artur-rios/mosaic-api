using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     The device session of the device that registered (FR-AC-09): its access token and its renewal token, which
///     the app keeps in secure storage. The renewal token is shown this once; the server keeps only its hash.
/// </summary>
public class RegisterCommandOutput : CommandOutput
{
    public Guid AccountId { get; init; }

    public Guid DeviceId { get; init; }

    public string AccessToken { get; init; } = string.Empty;

    public DateTimeOffset AccessTokenExpiresAt { get; init; }

    public string RenewalToken { get; init; } = string.Empty;

    public DateTimeOffset RenewalTokenExpiresAt { get; init; }
}
