using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Shared.Billing;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     What a change of plan would do (UC-73 step 1), from Paddle's preview: when it applies and what is charged, tax
///     included, in the subscription's currency; or why it is refused, as the change would be.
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

    /// <summary>What is charged now; <see langword="null" /> when nothing is.</summary>
    public PlanChargeOutput? ChargeNow { get; init; }

    /// <summary>What each renewal bills from then, and when the next is.</summary>
    public PlanChargeOutput? Renewal { get; init; }

    /// <summary>Why the change is refused; <see langword="null" /> when it is not.</summary>
    public PlanChangeRefusal? Refusal { get; init; }
}

/// <summary>An amount Paddle charges.</summary>
/// <param name="AmountMinor">In the currency's lowest denomination: cents, centavos.</param>
/// <param name="Currency">The ISO 4217 code, such as <c>USD</c> or <c>BRL</c>.</param>
/// <param name="At">When it is charged; <see langword="null" /> for now.</param>
public sealed record PlanChargeOutput(long AmountMinor, string Currency, DateTimeOffset? At = null);
