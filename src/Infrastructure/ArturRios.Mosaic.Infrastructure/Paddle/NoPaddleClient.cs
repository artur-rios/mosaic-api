using ArturRios.Mosaic.Shared.Health;
using ArturRios.Mosaic.Shared.Payments;

namespace ArturRios.Mosaic.Infrastructure.Paddle;

/// <summary>
///     <see cref="IPaddleClient" /> on a server without payments: <b>it reaches nothing</b>. Nothing asks it, since every
///     billing endpoint is refused first; it answers as Paddle would be out of reach if anything did.
/// </summary>
/// <remarks>With payments, <see cref="PaddleClient" /> is registered instead.</remarks>
public sealed class NoPaddleClient : IPaddleClient
{
    public Task<string> CheckAvailabilityAsync(CancellationToken cancellationToken) =>
        Task.FromResult(HealthStatuses.Unhealthy);

    public Task<bool> CancelSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    public Task<PaddleCheckout?> CreateCheckoutAsync(string priceId, Guid accountId, CancellationToken cancellationToken) =>
        Task.FromResult<PaddleCheckout?>(null);

    public Task<PaddleUpdate> ChangeItemsAsync(PaddleItemsChange change, CancellationToken cancellationToken) =>
        Task.FromResult(new PaddleUpdate(PaddleUpdateOutcome.Unavailable));

    public Task<PaddleUpdatePreview> PreviewItemsChangeAsync(PaddleItemsChange change,
        CancellationToken cancellationToken) =>
        Task.FromResult(new PaddleUpdatePreview(PaddleUpdateOutcome.Unavailable));

    public Task<PaddlePortalSession?> CreatePortalSessionAsync(string customerId, string subscriptionId,
        CancellationToken cancellationToken) =>
        Task.FromResult<PaddlePortalSession?>(null);
}
