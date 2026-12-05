namespace ArturRios.Mosaic.Shared.Sync;

/// <summary>
///     Whether an account may upload, and within which limits (UC-15 step 3, AF-04, AF-05, AF-10; FR-SY-13, FR-SY-14,
///     FR-BL-02, FR-BL-14).
/// </summary>
/// <param name="SubscriptionActive">
///     Whether the server stores the account's uploads: always without payments; on the hosted server only with an
///     active subscription or a grant.
/// </param>
/// <param name="PaymentsEnabled">Whether the server takes payments: the hosted service, whose app offers plans.</param>
/// <param name="ItemBytes">The item limit in bytes; <see langword="null" /> for none.</param>
/// <param name="QuotaBytes">The account's storage quota in bytes; <see langword="null" /> for none.</param>
public sealed record UploadAllowance(bool SubscriptionActive, bool PaymentsEnabled, long? ItemBytes, long? QuotaBytes);

/// <summary>
///     Decides an account's <see cref="UploadAllowance" />: from the configuration on a server without payments, from the
///     account's subscription or grant on the hosted one (M-09).
/// </summary>
public interface IUploadAllowance
{
    Task<UploadAllowance> ForAccountAsync(Guid accountId, CancellationToken cancellationToken);
}
