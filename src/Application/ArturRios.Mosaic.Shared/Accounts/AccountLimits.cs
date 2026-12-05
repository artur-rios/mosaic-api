namespace ArturRios.Mosaic.Shared.Accounts;

/// <summary>
///     What decides an account's plan and quota on this server (FR-BL-14, Operations &amp; Infrastructure Document §3):
///     whether it takes payments and, when it does not, the configured storage quota.
/// </summary>
/// <param name="PaymentsEnabled">
///     Whether the server takes payments: the hosted service. Then an account's plan sets its quota; without payments, a
///     self-hosted server, there are no plans.
/// </param>
/// <param name="ConfiguredQuotaBytes">
///     <c>MOSAIC_QUOTA_ACCOUNT_BYTES</c>, the storage quota of every account on a server without payments;
///     <see langword="null" /> for no limit. Never set with payments, where the plan's quota applies.
/// </param>
/// <param name="ConfiguredItemBytes">
///     <c>MOSAIC_QUOTA_ITEM_BYTES</c>, the item limit on a server without payments (FR-SY-13); <see langword="null" />
///     for no limit. Never set with payments, where the plan's item limit applies.
/// </param>
public sealed record AccountLimits(bool PaymentsEnabled, long? ConfiguredQuotaBytes, long? ConfiguredItemBytes = null)
{
    /// <summary>A server without payments or a quota: a self-hoster's default.</summary>
    public static AccountLimits Unlimited { get; } = new(false, null);
}
