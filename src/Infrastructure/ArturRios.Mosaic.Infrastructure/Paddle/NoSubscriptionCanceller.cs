using ArturRios.Mosaic.Shared.Billing;

namespace ArturRios.Mosaic.Infrastructure.Paddle;

/// <summary>
///     The subscription cancellation of a closure (UC-08 step 4, FR-AC-15) on a server without payments: <b>there is
///     nothing to cancel</b>. No account has a subscription there, so the closure goes on without calling Paddle.
/// </summary>
/// <remarks>With payments, <see cref="PaddleSubscriptionCanceller" /> is registered instead.</remarks>
public sealed class NoSubscriptionCanceller : ISubscriptionCanceller
{
    public Task<bool> CancelAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult(true);
}
