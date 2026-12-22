using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Billing;

/// <summary>When a change of plan or period applies (UC-73).</summary>
public enum PlanChangeTiming
{
    /// <summary>At once: the provider charges for it now, and its event applies it.</summary>
    Now,

    /// <summary>At the next renewal: the provider schedules it, and bills the new price from then.</summary>
    Renewal
}

/// <summary>
///     The rules of changing a paid plan (UC-73, BR-63, BR-64): when a change applies, and whether the stored data must fit
///     it.
/// </summary>
/// <remarks>
///     The provider decides when a change applies, and the server tells the User what it will do. A longer period applies
///     at once, starting a new period with the unused time credited, whatever the plan; a shorter period waits for the
///     renewal; within the same period, a bigger plan applies at once, charging the difference for the rest of the period,
///     and a smaller one waits for the renewal, since the period is paid.
/// </remarks>
public static class PlanChanges
{
    /// <summary>When the change from <paramref name="from" /> to <paramref name="to" /> applies.</summary>
    public static PlanChangeTiming TimingOf(PlanChoice from, PlanChoice to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        if (to.Period != from.Period)
        {
            return to.Period > from.Period ? PlanChangeTiming.Now : PlanChangeTiming.Renewal;
        }

        return ShrinksStorage(from.Plan, to.Plan) ? PlanChangeTiming.Renewal : PlanChangeTiming.Now;
    }

    /// <summary>Whether <paramref name="to" /> stores less than <paramref name="from" />: a downgrade (FR-BL-06).</summary>
    public static bool ShrinksStorage(Plan from, Plan to) =>
        PlanCatalog.Of(to).StorageBytes < PlanCatalog.Of(from).StorageBytes;

    /// <summary>
    ///     How many of <paramref name="storedBytes" /> do not fit <paramref name="plan" />: what must be deleted before it
    ///     holds them (AF-02, AF-03); <see langword="null" /> when they fit.
    /// </summary>
    public static long? ExcessBytes(long storedBytes, Plan plan)
    {
        var excess = storedBytes - PlanCatalog.Of(plan).StorageBytes;

        return excess > 0 ? excess : null;
    }
}
