using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Shared.Billing;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     What a change of plan would do (UC-73 step 1): when the payment provider applies it, and the new plan's price from
///     its catalogue; or why it is refused, as the change would be. What is charged at once, prorated, the provider
///     shows when it charges.
/// </summary>
public class PreviewPlanChangeQueryOutput : QueryOutput
{
    /// <summary>The plan it moves to.</summary>
    public string? Plan { get; init; }

    /// <summary>The period it moves to.</summary>
    public string? Period { get; init; }

    /// <summary><c>Now</c>, or <c>Renewal</c> for a change that waits for it (step 3, AF-01).</summary>
    public string? When { get; init; }

    /// <summary>When a change for the renewal applies; <see langword="null" /> for one at once.</summary>
    public DateTimeOffset? EffectiveAt { get; init; }

    /// <summary>
    ///     The new plan's price for its period, in every currency the provider sells it in; <see langword="null" /> while
    ///     the provider's prices could not be read yet.
    /// </summary>
    public PlanPriceOutput? Price { get; init; }

    /// <summary>Why the change is refused; <see langword="null" /> when it is not.</summary>
    public PlanChangeRefusal? Refusal { get; init; }
}
