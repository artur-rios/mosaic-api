using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Sync;

namespace ArturRios.Mosaic.Infrastructure.Sync;

/// <summary>
///     An account's <see cref="UploadAllowance" /> on a server without payments (UC-15 AF-10, FR-BL-14).
/// </summary>
/// <remarks>
///     <para>
///         <b>Without payments</b> (a self-hosted server) every account uploads, held to the configured item limit
///         (<c>MOSAIC_QUOTA_ITEM_BYTES</c>) and quota (<c>MOSAIC_QUOTA_ACCOUNT_BYTES</c>), unlimited when unset.
///     </para>
///     <para>
///         <b>With payments</b> (the hosted service) <see cref="SubscriptionUploadAllowance" /> is registered instead: an
///         account uploads only while its subscription or grant accepts uploads (FR-BL-02). Should this class be used there,
///         it refuses every upload, as AF-10 says.
///     </para>
/// </remarks>
public sealed class ConfiguredUploadAllowance(AccountLimits limits) : IUploadAllowance
{
    public Task<UploadAllowance> ForAccountAsync(Guid accountId, CancellationToken cancellationToken) =>
        Task.FromResult(limits.PaymentsEnabled
            ? new UploadAllowance(false, true, null, null)
            : new UploadAllowance(true, false, limits.ConfiguredItemBytes, limits.ConfiguredQuotaBytes));
}
