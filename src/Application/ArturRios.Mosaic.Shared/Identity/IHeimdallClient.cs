using ArturRios.Mosaic.Shared.Health;

namespace ArturRios.Mosaic.Shared.Identity;

/// <summary>
///     The one way the server reaches Heimdall (Operations &amp; Infrastructure Document, IR-04). It follows no
///     redirect, bounds each answer's size and time, never logs a body, and fails closed with a
///     <see cref="HeimdallFailure" />. The identity use cases (UC-01 onwards) add their calls to it.
/// </summary>
public interface IHeimdallClient
{
    /// <summary>
    ///     How Heimdall is doing, from its readiness probe: <see cref="HealthStatuses.Healthy" /> when it is
    ///     ready, <see cref="HealthStatuses.Degraded" /> when it answers but is not ready, and
    ///     <see cref="HealthStatuses.Unhealthy" /> when it cannot be reached.
    /// </summary>
    Task<string> CheckReadinessAsync(CancellationToken cancellationToken);
}
