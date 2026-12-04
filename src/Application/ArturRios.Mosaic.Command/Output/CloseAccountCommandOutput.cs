using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     A closure's answer (UC-08): the account is closed, or the password re-authentication was answered with a
///     two-factor challenge, to send back with its code to the same endpoint. Nothing is deleted until the
///     re-authentication completes.
/// </summary>
public class CloseAccountCommandOutput : CommandOutput
{
    /// <summary>Whether the account is closed: everything the server kept for it is deleted.</summary>
    public bool Closed { get; init; }

    /// <summary>Whether this is a challenge to answer before anything is deleted.</summary>
    public bool RequiresTwoFactor { get; init; }

    /// <summary>The challenge, sent back with its code; set only when <see cref="RequiresTwoFactor" />.</summary>
    public string? ChallengeToken { get; init; }

    /// <summary>The second factors the identity can answer by: <c>App</c>, <c>Email</c> or both; with the challenge.</summary>
    public IReadOnlyList<string>? TwoFactorMethods { get; init; }
}
