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
}
