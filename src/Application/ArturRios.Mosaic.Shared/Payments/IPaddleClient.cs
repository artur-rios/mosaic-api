using ArturRios.Mosaic.Shared.Health;

namespace ArturRios.Mosaic.Shared.Payments;

/// <summary>
///     The one way the server reaches Paddle Billing's API (Operations &amp; Infrastructure Document, IR-23):
///     the sandbox or the live API by <c>MOSAIC_PADDLE_ENVIRONMENT</c>, authenticated with the API key, never
///     logging a body. The billing use cases (UC-72 onwards) add their calls to it.
/// </summary>
public interface IPaddleClient
{
    /// <summary>
    ///     Whether Paddle's API answers the server's key: <see cref="HealthStatuses.Healthy" /> or
    ///     <see cref="HealthStatuses.Unhealthy" />.
    /// </summary>
    Task<string> CheckAvailabilityAsync(CancellationToken cancellationToken);

    /// <summary>
    ///     Cancels the Paddle subscription <paramref name="subscriptionId" /> at once, so Paddle bills it no more (UC-08
    ///     step 4, FR-BL-12). Answers whether it is cancelled: <see langword="true" /> when Paddle cancelled it now, had
    ///     cancelled it already, or does not know it; <see langword="false" /> when it could not be told now. Never throws
    ///     for Paddle's answer or its absence.
    /// </summary>
    Task<bool> CancelSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken);
}
