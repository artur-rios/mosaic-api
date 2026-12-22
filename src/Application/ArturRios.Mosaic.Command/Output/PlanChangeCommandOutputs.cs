using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Shared.Billing;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     A change of plan made (UC-73): applied by the payment provider at once, its event applying the plan (step 2), or
///     scheduled with it for the renewal (step 3, AF-01); or why it is refused.
/// </summary>
public class ChangePlanCommandOutput : CommandOutput
{
    /// <summary>The plan it moves to.</summary>
    public string? Plan { get; init; }

    /// <summary>The period it moves to.</summary>
    public string? Period { get; init; }

    /// <summary><c>Now</c>, or <c>Renewal</c> for a change scheduled for it.</summary>
    public string? When { get; init; }

    /// <summary>When a scheduled change applies; <see langword="null" /> for one at once.</summary>
    public DateTimeOffset? EffectiveAt { get; init; }

    /// <summary>The subscription after a scheduled change, as <c>SubscriptionChanged</c> shows it.</summary>
    public SubscriptionView? Subscription { get; init; }

    /// <summary>Why the change is refused; <see langword="null" /> when it is not.</summary>
    public PlanChangeRefusal? Refusal { get; init; }
}

/// <summary>The plan kept (UC-73 AF-04): the subscription without a scheduled change; or why it could not be cleared.</summary>
public class KeepPlanCommandOutput : CommandOutput
{
    /// <summary>The subscription, as <c>SubscriptionChanged</c> shows it; <see langword="null" /> without one.</summary>
    public SubscriptionView? Subscription { get; init; }

    /// <summary>Why the scheduled change could not be cleared; <see langword="null" /> when it was.</summary>
    public PlanChangeRefusal? Refusal { get; init; }
}
