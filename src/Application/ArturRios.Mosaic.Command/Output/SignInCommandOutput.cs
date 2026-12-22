using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     A sign-in's answer (UC-02): the device session of the device signed in (FR-AC-09), or, when Heimdall asks for
///     a second factor, the challenge to answer at <c>POST /api/auth/2fa/verify</c> (AF-01). The renewal token is
///     shown this once; the server keeps only its hash.
/// </summary>
public class SignInCommandOutput : CommandOutput
{
    /// <summary>Whether this is a challenge rather than a session.</summary>
    public bool RequiresTwoFactor { get; init; }

    /// <summary>The challenge, sent back with its code; set only when <see cref="RequiresTwoFactor" />.</summary>
    public string? ChallengeToken { get; init; }

    /// <summary>The second factors the identity can answer by: <c>App</c>, <c>Email</c> or both; with the challenge.</summary>
    public IReadOnlyList<string>? TwoFactorMethods { get; init; }

    public Guid? AccountId { get; init; }

    public Guid? DeviceId { get; init; }

    public string? AccessToken { get; init; }

    public DateTimeOffset? AccessTokenExpiresAt { get; init; }

    public string? RenewalToken { get; init; }

    public DateTimeOffset? RenewalTokenExpiresAt { get; init; }

    /// <summary>
    ///     Whether the account already has a vault, so the app unlocks it (UC-10) rather than creating it (UC-09).
    /// </summary>
    public bool HasVault { get; init; }
}
