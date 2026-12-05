using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Sync;

namespace ArturRios.Mosaic.Infrastructure.Sync;

/// <summary>
///     An account's <see cref="UploadAllowance" /> as this server decides it today (UC-15 AF-10, FR-BL-02, FR-BL-14).
/// </summary>
/// <remarks>
///     <para>
///         <b>Without payments</b> (a self-hosted server) every account uploads, held to the configured item limit
///         (<c>MOSAIC_QUOTA_ITEM_BYTES</c>) and quota (<c>MOSAIC_QUOTA_ACCOUNT_BYTES</c>), unlimited when unset.
///     </para>
///     <para>
///         <b>With payments</b> (the hosted service) an account uploads only with an active subscription or a grant
///         (FR-BL-02). Neither exists until billing (M-09: UC-74, UC-76), so no account has one and every upload is refused
///         as AF-10 says, while the app keeps the changes on the device. Billing replaces this registration with one that
///         reads the account's subscription, grant and plan limits.
///     </para>
/// </remarks>
public sealed class ConfiguredUploadAllowance(AccountLimits limits) : IUploadAllowance
{
    public Task<UploadAllowance> ForAccountAsync(Guid accountId, CancellationToken cancellationToken) =>
        Task.FromResult(limits.PaymentsEnabled
            ? new UploadAllowance(false, true, null, null)
            : new UploadAllowance(true, false, limits.ConfiguredItemBytes, limits.ConfiguredQuotaBytes));
}
