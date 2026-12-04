using ArturRios.Mosaic.Shared.Billing;

namespace ArturRios.Mosaic.Infrastructure.Paddle;

/// <summary>
///     The subscription cancellation of a closure (UC-08 step 4, FR-AC-15) as it stands today: <b>there is nothing to
///     cancel</b>. Subscriptions arrive with billing (M-09); until then no account has one, so every account is left
///     without a live subscription, and the closure goes on without calling Paddle.
/// </summary>
/// <remarks>
///     When billing records subscriptions, a canceller that cancels the account's Paddle subscription at once replaces
///     this class's registration (<c>ISubscriptionCanceller</c>); the closure already calls it before deleting anything.
/// </remarks>
public sealed class NoSubscriptionCanceller : ISubscriptionCanceller
{
    public Task<bool> CancelAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult(true);
}
