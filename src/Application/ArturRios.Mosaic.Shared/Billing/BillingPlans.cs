using ArturRios.Billing;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>
///     How the server names its plans and periods to the payment provider, and to the apps: the provider's plan codes are
///     the plans' names in lower case (<c>sync</c>, <c>syncplus</c>, <c>syncpro</c>), which
///     <c>MOSAIC_MONETA_PRICE_IDS</c> maps to its prices, monthly and yearly.
/// </summary>
public static class BillingPlans
{
    /// <summary>Every plan code, which <c>MOSAIC_MONETA_PRICE_IDS</c> must map, each with a monthly and a yearly price.</summary>
    public static IReadOnlyCollection<string> Codes { get; } = [.. Enum.GetValues<Plan>().Select(CodeOf)];

    /// <summary>The provider's code of <paramref name="plan" />.</summary>
    public static string CodeOf(Plan plan) => plan.ToString().ToLowerInvariant();

    /// <summary>The provider's cycle of <paramref name="period" />.</summary>
    public static BillingCycles CycleOf(BillingPeriod period) =>
        period == BillingPeriod.Yearly ? BillingCycles.Yearly : BillingCycles.Monthly;

    /// <summary>
    ///     The plan and period of the provider's <paramref name="code" /> and <paramref name="cycle" />;
    ///     <see langword="null" /> for a code the server does not sell, or no cycle.
    /// </summary>
    public static PlanChoice? ChoiceOf(string? code, BillingCycles? cycle)
    {
        var plan = Enum.GetValues<Plan>().Select(value => (Plan?)value)
            .FirstOrDefault(value => string.Equals(CodeOf(value!.Value), code, StringComparison.OrdinalIgnoreCase));

        return plan is { } found && cycle is { } given
            ? new PlanChoice(found, given == BillingCycles.Yearly ? BillingPeriod.Yearly : BillingPeriod.Monthly)
            : null;
    }

    /// <summary>
    ///     The plan and period the apps name, as <c>GET /api/server</c> names them (<c>SyncPlus</c>, <c>Yearly</c>), by
    ///     their exact names; <see langword="null" /> for anything else.
    /// </summary>
    public static PlanChoice? Named(string? plan, string? period) =>
        Named<Plan>(plan) is { } named && Named<BillingPeriod>(period) is { } cycle
            ? new PlanChoice(named, cycle)
            : null;

    private static T? Named<T>(string? name) where T : struct, Enum =>
        Enum.GetValues<T>().Select(value => (T?)value).FirstOrDefault(value => value.ToString() == name);
}
