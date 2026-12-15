using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Shared.Billing;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     What the Owner's commands answer alike (UC-77): a two-factor challenge to send back with its code, or why the
///     command was refused.
/// </summary>
public abstract class OwnerCommandOutput : CommandOutput
{
    /// <summary>Whether this is a challenge to answer before anything changes.</summary>
    public bool RequiresTwoFactor { get; init; }

    /// <summary>The challenge, sent back with its code; set only when <see cref="RequiresTwoFactor" />.</summary>
    public string? ChallengeToken { get; init; }

    /// <summary>The second factors the identity can answer by: <c>App</c>, <c>Email</c> or both; with the challenge.</summary>
    public IReadOnlyList<string>? TwoFactorMethods { get; init; }

    /// <summary>Why it was refused; <see langword="null" /> when it was not.</summary>
    public GrantRefusal? Refusal { get; init; }
}

/// <summary>A plan granted (UC-77 step 2): the account's subscription as its devices are told it, and what it replaced.</summary>
public class GrantPlanCommandOutput : OwnerCommandOutput
{
    /// <summary>The account's subscription now, as <c>SubscriptionChanged</c> shows it; nothing about the account.</summary>
    public SubscriptionView? Subscription { get; init; }

    /// <summary><c>None</c>, <c>Grant</c> or <c>Subscription</c>: what the grant took the place of.</summary>
    public string? Replaced { get; init; }
}

/// <summary>A grant removed (UC-77 step 4): the account's subscription, ended, and when the server deletes its vault.</summary>
public class RemoveGrantCommandOutput : OwnerCommandOutput
{
    /// <summary>The account's subscription now, as <c>SubscriptionChanged</c> shows it.</summary>
    public SubscriptionView? Subscription { get; init; }

    /// <summary>When the server deletes the account's vault (UC-76).</summary>
    public DateTimeOffset? VaultDeletesAt { get; init; }
}
