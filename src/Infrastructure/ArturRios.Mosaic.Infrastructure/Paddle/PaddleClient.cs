using ArturRios.Mosaic.Shared.Health;
using ArturRios.Mosaic.Shared.Payments;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Paddle;

/// <summary>
///     <see cref="IPaddleClient" /> over the <see cref="HttpClient" /> its registration configures: Paddle's
///     address for the environment, the API key as a bearer token, <see cref="Timeout" />, no redirects followed
///     and no request logging (<c>AddInfrastructure</c>).
/// </summary>
/// <remarks>
///     Never logs a body, the request's or the answer's, nor the key (NFR-10): a failure is logged with the
///     HTTP status alone.
/// </remarks>
public sealed class PaddleClient(HttpClient http, ILogger<PaddleClient> logger) : IPaddleClient
{
    /// <summary>The longest a call may take, connection included.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>
    ///     The cheapest call that proves the key works: the list of event types, which needs any valid key
    ///     and changes nothing.
    /// </summary>
    public const string AvailabilityPath = "event-types";

    public async Task<string> CheckAvailabilityAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(AvailabilityPath, HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            var code = (int)response.StatusCode;

            if (code is >= 200 and < 300)
            {
                return HealthStatuses.Healthy;
            }

            logger.LogWarning("Paddle's API answered {StatusCode} to the availability check", code);

            return HealthStatuses.Unhealthy;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Paddle's API could not be reached: {Reason}", exception.GetType().Name);

            return HealthStatuses.Unhealthy;
        }
    }
}
