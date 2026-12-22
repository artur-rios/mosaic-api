using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Billing;

/// <summary>A plan's limits (System Requirements Document §4.9.1).</summary>
/// <param name="Plan">The plan.</param>
/// <param name="StorageBytes">The most an account on the plan may store, in bytes (powers of 1024: 1 GB is 1024³ bytes).</param>
/// <param name="ItemBytes">The largest item an account on the plan may upload, in bytes (powers of 1024).</param>
public sealed record PlanTerms(Plan Plan, long StorageBytes, long ItemBytes);

/// <summary>
///     The hosted server's plans (System Requirements Document §4.9.1): the one place the server holds their storage and
///     item size. Their prices are the payment provider's catalogue's, which the server maps to plans through its
///     configuration (<c>MOSAIC_MONETA_PRICE_IDS</c>).
/// </summary>
/// <remarks>Sizes count in powers of 1024, as the apps show them: 1 GB is 1024³ bytes, 50 MB is 50 × 1024² bytes.</remarks>
public static class PlanCatalog
{
    private const long MegaByte = 1024L * 1024;
    private const long GigaByte = 1024L * MegaByte;

    /// <summary>Every plan, smallest first.</summary>
    public static IReadOnlyList<PlanTerms> All { get; } =
    [
        new PlanTerms(Plan.Sync, 1 * GigaByte, 50 * MegaByte),
        new PlanTerms(Plan.SyncPlus, 10 * GigaByte, 200 * MegaByte),
        new PlanTerms(Plan.SyncPro, 100 * GigaByte, 200 * MegaByte)
    ];

    /// <summary>The terms of <paramref name="plan" />.</summary>
    public static PlanTerms Of(Plan plan) => All.Single(terms => terms.Plan == plan);
}
