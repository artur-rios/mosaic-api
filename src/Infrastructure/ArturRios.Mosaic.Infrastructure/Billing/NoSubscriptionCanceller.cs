using ArturRios.Mosaic.Shared.Billing;

namespace ArturRios.Mosaic.Infrastructure.Billing;

/// <summary>
///     The subscription cancellation of a closure (UC-08 step 4, FR-AC-15) on a server without payments: <b>there is
///     nothing to cancel</b>. No account has a paid subscription there, so the closure goes on without calling anyone.
/// </summary>
/// <remarks>With payments, <see cref="BillingSubscriptionCanceller" /> is registered instead.</remarks>
public sealed class NoSubscriptionCanceller : ISubscriptionCanceller
{
    public Task<bool> CancelAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult(true);
}
