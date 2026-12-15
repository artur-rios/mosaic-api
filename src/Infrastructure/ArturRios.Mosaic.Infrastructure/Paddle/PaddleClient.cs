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
        if (!IsSubscriptionId(subscriptionId))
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

    /// <summary>
    ///     Whether <paramref name="value" /> may be one of Paddle's subscription identifiers (<c>sub_…</c>), and so may be
    ///     put in a request's path.
    /// </summary>
    private static bool IsSubscriptionId(string? value) =>
        value is { Length: > 4 and <= 64 } && value.StartsWith("sub_", StringComparison.Ordinal)
                                          && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>
    ///     Replaces a subscription's item with another price (developer.paddle.com, API reference: <i>Update a
    ///     subscription</i>): <c>PATCH /subscriptions/{id}</c> with the one item, the proration billing mode, and, for a
    ///     charge now, <c>on_payment_failure</c> <c>prevent_change</c>, so an upgrade not paid changes nothing. Paddle's
    ///     refusals are told by their error code; Paddle's body is never logged, only its status and code.
    /// </summary>
    public async Task<PaddleUpdate> ChangeItemsAsync(PaddleItemsChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        var (outcome, data) = await PatchAsync(change, $"subscriptions/{change.SubscriptionId}", "a subscription's change",
            cancellationToken);

        return new PaddleUpdate(outcome, outcome == PaddleUpdateOutcome.Updated ? Time(data, "updated_at") : null);
    }

    /// <summary>
    ///     Previews a change of a subscription's item (<i>Preview an update to a subscription</i>):
    ///     <c>PATCH /subscriptions/{id}/preview</c> with the body the change would have. What is charged now is
    ///     <c>update_summary.result</c> when its action is <c>charge</c>; what each renewal bills is
    ///     <c>recurring_transaction_details.totals.grand_total</c>, tax included, from <c>next_billed_at</c>. Amounts are
    ///     strings in the currency's lowest denomination.
    /// </summary>
    public async Task<PaddleUpdatePreview> PreviewItemsChangeAsync(PaddleItemsChange change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        var (outcome, data) = await PatchAsync(change, $"subscriptions/{change.SubscriptionId}/preview",
            "a subscription change's preview", cancellationToken);

        if (outcome != PaddleUpdateOutcome.Updated)
        {
            return new PaddleUpdatePreview(outcome);
        }

        var currency = Text(data, "currency_code");
        PaddleAmount? chargeNow = null;

        if (Child(Child(data, "update_summary"), "result") is { } result && Text(result, "action") == "charge"
            && Minor(result, "amount") is > 0 and var charged && Text(result, "currency_code") is { } chargedIn)
        {
            chargeNow = new PaddleAmount(charged, chargedIn);
        }

        var totals = Child(Child(data, "recurring_transaction_details"), "totals");
        var renewal = Minor(totals, "grand_total") is { } total && (Text(totals, "currency_code") ?? currency) is { } code
            ? new PaddleAmount(total, code)
            : null;

        return new PaddleUpdatePreview(outcome, chargeNow, renewal, Time(data, "next_billed_at"));
    }

    /// <summary>The body of a change of a subscription's item, as Paddle names its fields.</summary>
    private static Dictionary<string, object> ChangeBody(PaddleItemsChange change)
    {
        var body = new Dictionary<string, object>
        {
            ["items"] = new[] { new { price_id = change.PriceId, quantity = 1 } },
            ["proration_billing_mode"] = change.Billing switch
            {
                PaddleBilling.ProratedImmediately => "prorated_immediately",
                _ => "do_not_bill"
            }
        };

        if (change.Billing == PaddleBilling.ProratedImmediately)
        {
            body["on_payment_failure"] = "prevent_change";
        }

        if (change.NextBilledAt is { } next)
        {
            body["next_billed_at"] = next.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFF'Z'",
                System.Globalization.CultureInfo.InvariantCulture);
        }

        return body;
    }

    /// <summary>
    ///     Sends a change of a subscription's item to <paramref name="path" />, answering what Paddle did and its
    ///     <c>data</c>, cloned, when it did it.
    /// </summary>
    private async Task<(PaddleUpdateOutcome, JsonElement?)> PatchAsync(PaddleItemsChange change, string path,
        string what, CancellationToken cancellationToken)
    {
        if (!IsSubscriptionId(change.SubscriptionId))
        {
            logger.LogWarning("Did not ask Paddle for {What} of a subscription whose identifier is not one of Paddle's",
                what);

            return (PaddleUpdateOutcome.Refused, null);
        }

        try
        {
            using var response = await http.PatchAsJsonAsync(path, ChangeBody(change), cancellationToken);
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            var root = Parse(text);

            if (response.IsSuccessStatusCode)
            {
                return (PaddleUpdateOutcome.Updated, Child(root, "data"));
            }

            var code = Text(Child(root, "error"), "code");
            var outcome = OutcomeOf(response.StatusCode, code);

            logger.LogWarning("Paddle's API answered {StatusCode} ({Code}) to {What}", (int)response.StatusCode,
                code is not null && code.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_')
                    ? code
                    : "no code", what);

            return (outcome, null);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Paddle's API could not be reached for {What}: {Reason}", what, exception.GetType().Name);

            return (PaddleUpdateOutcome.Unavailable, null);
        }
    }

    /// <summary>What a refusal of a change means, by Paddle's error code (developer.paddle.com, <i>Errors</i>).</summary>
    private static PaddleUpdateOutcome OutcomeOf(HttpStatusCode status, string? code) => code switch
    {
        "subscription_payment_declined" => PaddleUpdateOutcome.PaymentDeclined,
        "subscription_update_when_past_due" => PaddleUpdateOutcome.PastDue,
        "subscription_locked_pending_changes" or "subscription_update_when_canceled"
            or "subscription_is_canceled_action_invalid" => PaddleUpdateOutcome.Cancelled,
        "subscription_locked_renewal" or "subscription_locked_processing"
            or "subscription_next_billed_at_too_soon" => PaddleUpdateOutcome.RenewalLocked,
        _ when (int)status is >= 400 and < 500 && status is not (HttpStatusCode.Unauthorized
            or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout) =>
            PaddleUpdateOutcome.Refused,
        _ => PaddleUpdateOutcome.Unavailable
    };

    /// <summary>The JSON in <paramref name="text" />, cloned; null when it is not JSON.</summary>
    private static JsonElement? Parse(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);

            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? Child(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var child)
                                                             && child.ValueKind == JsonValueKind.Object
            ? child
            : null;

    private static string? Text(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var child)
                                                             && child.ValueKind == JsonValueKind.String
            ? child.GetString()
            : null;

    /// <summary>An amount in the lowest denomination, which Paddle sends as a string of digits.</summary>
    private static long? Minor(JsonElement? element, string name) =>
        Text(element, name) is { Length: > 0 and <= 18 } digits && digits.All(char.IsAsciiDigit)
            ? long.Parse(digits, System.Globalization.CultureInfo.InvariantCulture)
            : null;

    private static DateTimeOffset? Time(JsonElement? element, string name) =>
        Text(element, name) is { } text && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var time)
            ? time.ToUniversalTime()
            : null;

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

    /// <summary>
    ///     Creates a session of the customer portal (developer.paddle.com, API reference: <i>Create a customer portal
    ///     session</i>): <c>POST /customers/{customer_id}/portal-sessions</c> with <c>subscription_ids</c> naming the one
    ///     subscription, and nothing else. Paddle answers <c>urls.general.overview</c>, and for the subscription
    ///     <c>cancel_subscription</c> and <c>update_subscription_payment_method</c>. A link is taken only when
    ///     <see cref="PortalUrl" /> accepts it; an overview on another host than Paddle's portal's is logged by its host
    ///     alone, so the Owner sees Paddle moved it, and answers no session. The links carry the customer's token: neither
    ///     they nor Paddle's body are ever logged.
    /// </summary>
    public async Task<PaddlePortalSession?> CreatePortalSessionAsync(string customerId, string subscriptionId,
        CancellationToken cancellationToken)
    {
        if (!IsCustomerId(customerId) || !IsSubscriptionId(subscriptionId))
        {
            logger.LogWarning("Did not ask Paddle for a customer portal session of an identifier that is not one of Paddle's");

            return null;
        }

        try
        {
            using var response = await http.PostAsJsonAsync($"customers/{customerId}/portal-sessions",
                new { subscription_ids = new[] { subscriptionId } }, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Paddle's API answered {StatusCode} to a customer portal session",
                    (int)response.StatusCode);

                return null;
            }

            var urls = Child(Child(Parse(await response.Content.ReadAsStringAsync(cancellationToken)), "data"), "urls");

            if (Text(Child(urls, "general"), "overview") is not { } overviewText)
            {
                logger.LogWarning("Paddle answered a customer portal session without its overview");

                return null;
            }

            if (PortalUrl(overviewText) is not { } overview)
            {
                if (Uri.TryCreate(overviewText, UriKind.Absolute, out var unexpected) && unexpected.Host.Length > 0
                                                                                      && !IsPortalHost(unexpected.Host))
                {
                    logger.LogWarning("Paddle answered a customer portal link on an unexpected host {Host}",
                        unexpected.Host);
                }
                else
                {
                    logger.LogWarning("Paddle answered a customer portal session whose overview is not usable");
                }

                return null;
            }

            var links = urls is { } value && value.TryGetProperty("subscriptions", out var list)
                                          && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().FirstOrDefault(item => Text(item, "id") == subscriptionId)
                : default;
            JsonElement? mine = links.ValueKind == JsonValueKind.Object ? links : null;

            return new PaddlePortalSession(overview, PortalUrl(Text(mine, "cancel_subscription")),
                PortalUrl(Text(mine, "update_subscription_payment_method")));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Paddle's API could not be reached for a customer portal session: {Reason}",
                exception.GetType().Name);

            return null;
        }
    }

    /// <summary>Paddle's customer identifiers: <c>ctm_</c> and 26 lowercase letters or digits.</summary>
    private static bool IsCustomerId(string? value) =>
        value is { Length: 30 } && value.StartsWith("ctm_", StringComparison.Ordinal)
                                && value[4..].All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterLower(c));

    private static bool IsPortalHost(string host) =>
        PaddlePortalSession.Hosts.Contains(host, StringComparer.Ordinal);

    /// <summary>
    ///     <paramref name="value" /> as a link of Paddle's customer portal: absolute, <c>https</c> on the default port, on
    ///     one of <see cref="PaddlePortalSession.Hosts" />, without credentials, at most
    ///     <see cref="PaddlePortalSession.MaximumLength" /> long; otherwise null.
    /// </summary>
    public static Uri? PortalUrl(string? value) =>
        value is { Length: > 0 and <= PaddlePortalSession.MaximumLength }
        && Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort
        && url.UserInfo.Length == 0 && IsPortalHost(url.Host)
            ? url
            : null;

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
