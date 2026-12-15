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

    /// <summary>Where transactions are created (developer.paddle.com, API reference: <i>Create a transaction</i>).</summary>
    public const string TransactionsPath = "transactions";

    /// <summary>The query parameter of a checkout address naming its transaction (<i>Default payment link</i>).</summary>
    public const string TransactionParameter = "_ptxn";

    /// <summary>
    ///     Creates a transaction for one of <paramref name="priceId" /> (<c>POST /transactions</c>), with the account's
    ///     public identifier as its only custom data and no customer, address or email: Paddle asks for them on its page,
    ///     and copies the custom data to the subscription the payment creates. Paddle answers it as a draft whose
    ///     <c>checkout.url</c> is the default payment link with <c>_ptxn</c> set to it. That address is taken only when it is
    ///     absolute, <c>https</c> (or <c>http</c> to a loopback host, as the end-to-end tests' checkout page is), carries no
    ///     credentials, and names this transaction; anything else is a configuration Paddle's dashboard must fix (the
    ///     default payment link), logged without the body.
    /// </summary>
    public async Task<PaddleCheckout?> CreateCheckoutAsync(string priceId, Guid accountId,
        CancellationToken cancellationToken)
    {
        var request = new
        {
            items = new[] { new { price_id = priceId, quantity = 1 } },
            custom_data = new Dictionary<string, string> { [PaddleCheckout.AccountKey] = accountId.ToString() }
        };

        try
        {
            using var response = await http.PostAsJsonAsync(TransactionsPath, request, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Paddle's API answered {StatusCode} to a checkout's transaction", (int)response.StatusCode);

                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (CheckoutOf(document.RootElement) is { } checkout)
            {
                return checkout;
            }

            logger.LogWarning("Paddle created a transaction without a usable checkout address: check the default "
                              + "payment link in Paddle's checkout settings");

            return null;
        }
        catch (JsonException)
        {
            logger.LogWarning("Paddle's API answered a checkout's transaction with a body that could not be read");

            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Paddle's API could not be reached to create a checkout's transaction: {Reason}",
                exception.GetType().Name);

            return null;
        }
    }

    /// <summary>The transaction and its checkout address in Paddle's answer, or null when either is not usable.</summary>
    private static PaddleCheckout? CheckoutOf(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data)
                                                   || data.ValueKind != JsonValueKind.Object
                                                   || !data.TryGetProperty("id", out var idElement)
                                                   || idElement.ValueKind != JsonValueKind.String
                                                   || idElement.GetString() is not { } id
                                                   || !IsTransactionId(id)
                                                   || !data.TryGetProperty("checkout", out var checkout)
                                                   || checkout.ValueKind != JsonValueKind.Object
                                                   || !checkout.TryGetProperty("url", out var urlElement)
                                                   || urlElement.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return CheckoutUrl(urlElement.GetString(), id) is { } url ? new PaddleCheckout(id, url) : null;
    }

    /// <summary>Paddle's transaction identifiers: <c>txn_</c> and 26 lowercase letters or digits.</summary>
    public static bool IsTransactionId(string? value) =>
        value is { Length: 30 } && value.StartsWith("txn_", StringComparison.Ordinal)
                                && value[4..].All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterLower(c));

    /// <summary>
    ///     <paramref name="value" /> as a checkout address for <paramref name="transactionId" />: absolute, <c>https</c> or
    ///     <c>http</c> to a loopback host, without credentials, its <c>_ptxn</c> the transaction; otherwise null.
    /// </summary>
    public static Uri? CheckoutUrl(string? value, string transactionId)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 2048 || !Uri.TryCreate(value, UriKind.Absolute, out var url)
            || url.UserInfo.Length > 0 || url.Host.Length == 0
            || !(url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)))
        {
            return null;
        }

        var named = url.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair.Length == 2 && pair[0] == TransactionParameter)
            .Select(pair => Uri.UnescapeDataString(pair[1]))
            .ToList();

        return named is [var only] && only == transactionId ? url : null;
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
