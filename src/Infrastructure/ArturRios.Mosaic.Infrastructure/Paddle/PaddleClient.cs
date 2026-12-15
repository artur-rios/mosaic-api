using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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

    /// <summary>
    ///     Cancels a subscription at once (developer.paddle.com, API reference: <i>Cancel a subscription</i>):
    ///     <c>POST /subscriptions/{id}/cancel</c> with <c>effective_from</c> <c>immediately</c>. Paddle documents no error
    ///     for a subscription it cancelled already, so any other refusal of the request (4xx) is followed by
    ///     <c>GET /subscriptions/{id}</c>: a status of <c>canceled</c> is what was asked for. A subscription Paddle does not
    ///     know (404) bills nothing either. A failure of the key, a limit, Paddle's own error or no answer leave it to be
    ///     tried again.
    /// </summary>
    public async Task<bool> CancelSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(subscriptionId) || subscriptionId.Length > 64
                                                 || !subscriptionId.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            logger.LogWarning("Did not ask Paddle to cancel a subscription whose identifier is not one of Paddle's");

            return false;
        }

        try
        {
            using var response = await http.PostAsJsonAsync($"subscriptions/{subscriptionId}/cancel",
                new { effective_from = "immediately" }, cancellationToken);

            var code = (int)response.StatusCode;

            if (code is >= 200 and < 300 || response.StatusCode == HttpStatusCode.NotFound)
            {
                return true;
            }

            if (code is >= 400 and < 500 && response.StatusCode is not (HttpStatusCode.Unauthorized
                    or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))
            {
                return await IsCancelledAsync(subscriptionId, cancellationToken);
            }

            logger.LogWarning("Paddle's API answered {StatusCode} to a subscription's cancellation", code);

            return false;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Paddle's API could not be reached to cancel a subscription: {Reason}",
                exception.GetType().Name);

            return false;
        }
    }

    private async Task<bool> IsCancelledAsync(string subscriptionId, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync($"subscriptions/{subscriptionId}", cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Paddle's API answered {StatusCode} to reading a subscription it would not cancel",
                (int)response.StatusCode);

            return false;
        }

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            var cancelled = document.RootElement.TryGetProperty("data", out var data)
                            && data.ValueKind == JsonValueKind.Object
                            && data.TryGetProperty("status", out var status)
                            && status.ValueKind == JsonValueKind.String
                            && status.GetString() == "canceled";

            if (!cancelled)
            {
                logger.LogWarning("Paddle refused to cancel a subscription that is not cancelled");
            }

            return cancelled;
        }
        catch (JsonException)
        {
            logger.LogWarning("Paddle's API answered a subscription with a body that could not be read");

            return false;
        }
    }
}
