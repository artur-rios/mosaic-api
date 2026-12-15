using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Billing;

/// <summary>When a change of plan or period applies (UC-73).</summary>
public enum PlanChangeTiming
{
    /// <summary>At once: Paddle charges the difference for the rest of the period, and its notification applies it.</summary>
    Now,

    /// <summary>At the next renewal: the server schedules it, and Paddle bills the new price from then.</summary>
    Renewal
}

/// <summary>
///     The rules of changing a paid plan (UC-73, BR-63, BR-64): when a change applies, and whether the stored data must fit
///     it.
/// </summary>
/// <remarks>
///     A change that makes nothing smaller (a bigger plan, a longer period, or both) applies at once, charging the
///     difference for the rest of the period (BR-63): Paddle allows a change of billing period only at once or without
///     billing it. A change that makes anything smaller (a smaller plan, a shorter period, or a mix of a bigger and a smaller
///     part) waits for the renewal, since the period is paid and a renewal is never refunded (BR-64, BR-68). A
///     subscription paid with Pix always waits for the renewal: Paddle cannot charge Pix outside its mandate (AF-01).
/// </remarks>
public static class PlanChanges
{
    /// <summary>
    ///     How long before the renewal the server tells Paddle to bill a scheduled change from it: the daily job then has
    ///     three runs to reach Paddle before the renewal, and Paddle refuses any change within 30 minutes of it.
    /// </summary>
    public static readonly TimeSpan PaddleNotice = TimeSpan.FromDays(3);

    /// <summary>When the change from <paramref name="from" /> to <paramref name="to" /> applies.</summary>
    public static PlanChangeTiming TimingOf(PlanChoice from, PlanChoice to, bool paysWithPix)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        var smaller = ShrinksStorage(from.Plan, to.Plan) || to.Period < from.Period;

        return paysWithPix || smaller ? PlanChangeTiming.Renewal : PlanChangeTiming.Now;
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
