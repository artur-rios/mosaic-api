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
/// <param name="Plan">
///     The plan whose limits apply, on the hosted server while the subscription accepts uploads; <see langword="null" />
///     otherwise.
/// </param>
/// <param name="RenewsAt">When the plan renews or ends; <see langword="null" /> without a plan, or for a grant with no end.</param>
/// <param name="Granted">Whether the plan is the owner's grant (UC-77), which ends at <paramref name="RenewsAt" /> and never renews.</param>
/// <param name="PaymentOverdue">
///     Whether uploads are refused because the payment provider suspended the subscription for a payment overdue, which
///     paying it in the customer area ends; <see langword="false" /> otherwise.
/// </param>
public sealed record UploadAllowance(bool SubscriptionActive, bool PaymentsEnabled, long? ItemBytes, long? QuotaBytes,
    string? Plan = null, DateTimeOffset? RenewsAt = null, bool Granted = false, bool PaymentOverdue = false);

/// <summary>
///     Decides an account's <see cref="UploadAllowance" />: from the configuration on a server without payments, from the
///     account's subscription or grant on the hosted one (FR-BL-02).
/// </summary>
public interface IUploadAllowance
{
    Task<UploadAllowance> ForAccountAsync(Guid accountId, CancellationToken cancellationToken);
}
