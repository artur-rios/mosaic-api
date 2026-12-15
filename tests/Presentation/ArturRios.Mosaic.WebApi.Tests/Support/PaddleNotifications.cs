using System.Text;
using System.Text.Json;
using ArturRios.Mosaic.Infrastructure.Paddle;
using ArturRios.Util.Test.Functional;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>
///     Paddle's side of the notifications: bodies shaped as Paddle Billing's webhook reference shows them (envelope and
///     the fields the server reads), signed with the functional tests' notification secret as Paddle signs them
///     (<c>Paddle-Signature: ts=…;h1=…</c>), and posted to the server's endpoint.
/// </summary>
public static class PaddleNotifications
{
    public const string Route = "/api/paddle/notifications";

    /// <summary>The functional tests' price of each plan and period, as <see cref="FunctionalFixture.PaymentsOn" /> sets them.</summary>
    public const string SyncMonthly = "pri_functional_sync_monthly";
    public const string SyncPlusMonthly = "pri_functional_syncplus_monthly";
    public const string SyncProYearly = "pri_functional_syncpro_yearly";

    private static readonly JsonSerializerOptions s_json = new() { WriteIndented = false };

    public static string NewId(string prefix) => $"{prefix}_{Guid.NewGuid():N}";

    /// <summary>A notification of <paramref name="eventType" /> with <paramref name="data" />, occurred at <paramref name="occurredAt" />.</summary>
    public static string Envelope(string eventType, object data, DateTimeOffset occurredAt, string? notificationId = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["event_id"] = NewId("evt"),
            ["event_type"] = eventType,
            ["occurred_at"] = occurredAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ"),
            ["notification_id"] = notificationId ?? NewId("ntf"),
            ["data"] = data
        }, s_json);

    /// <summary>A subscription entity, as the <c>subscription.*</c> events carry it.</summary>
    public static Dictionary<string, object?> Subscription(string subscriptionId, Guid? accountId, string status = "active",
        string price = SyncPlusMonthly, DateTimeOffset? periodEndsAt = null, string? scheduledAction = null,
        DateTimeOffset? canceledAt = null, DateTimeOffset? firstBilledAt = null, string? transactionId = null) => new()
        {
            ["id"] = subscriptionId,
            ["status"] = status,
            ["customer_id"] = "ctm_01hv6y1jedq4p1n0yqn5ba3ky4",
            ["transaction_id"] = transactionId,
            ["first_billed_at"] = firstBilledAt?.UtcDateTime.ToString("O"),
            ["canceled_at"] = canceledAt?.UtcDateTime.ToString("O"),
            ["paused_at"] = null,
            ["current_billing_period"] = status is "canceled" or "paused" || periodEndsAt is null
            ? null
            : new { starts_at = periodEndsAt.Value.AddMonths(-1).UtcDateTime.ToString("O"), ends_at = periodEndsAt.Value.UtcDateTime.ToString("O") },
            ["scheduled_change"] = scheduledAction is null ? null : new { action = scheduledAction, effective_at = periodEndsAt?.UtcDateTime.ToString("O") },
            ["items"] = new[] { new { status = "active", quantity = 1, price = new { id = price } } },
            ["custom_data"] = accountId is { } id ? new Dictionary<string, object?> { ["mosaic_account_id"] = id.ToString() } : null
        };

    /// <summary>A completed transaction of a subscription, paid with <paramref name="method" />.</summary>
    public static Dictionary<string, object?> Transaction(string transactionId, string subscriptionId, Guid? accountId,
        DateTimeOffset billedAt, string method = "card", string origin = "web", string price = SyncPlusMonthly) => new()
        {
            ["id"] = transactionId,
            ["status"] = "completed",
            ["subscription_id"] = subscriptionId,
            ["customer_id"] = "ctm_01hv6y1jedq4p1n0yqn5ba3ky4",
            ["origin"] = origin,
            ["billed_at"] = billedAt.UtcDateTime.ToString("O"),
            ["billing_period"] = new { starts_at = billedAt.UtcDateTime.ToString("O"), ends_at = billedAt.AddMonths(1).UtcDateTime.ToString("O") },
            ["items"] = new[] { new { quantity = 1, price = new { id = price } } },
            ["payments"] = new[] { new { status = "captured", method_details = new { type = method } } },
            ["custom_data"] = accountId is { } id ? new Dictionary<string, object?> { ["mosaic_account_id"] = id.ToString() } : null
        };

    /// <summary>A refund of <paramref name="transactionId" />, asked for at <paramref name="createdAt" />; adjustments carry no custom data.</summary>
    public static Dictionary<string, object?> Refund(string transactionId, string subscriptionId, DateTimeOffset createdAt,
        string type = "full", string status = "approved") => new()
        {
            ["id"] = NewId("adj"),
            ["action"] = "refund",
            ["type"] = type,
            ["status"] = status,
            ["transaction_id"] = transactionId,
            ["subscription_id"] = subscriptionId,
            ["customer_id"] = "ctm_01hv6y1jedq4p1n0yqn5ba3ky4",
            ["created_at"] = createdAt.UtcDateTime.ToString("O"),
            ["totals"] = new { total = "3990", currency_code = "BRL" }
        };

    /// <summary>The <c>Paddle-Signature</c> Paddle would send for <paramref name="body" /> at <paramref name="at" />.</summary>
    public static string Sign(string body, DateTimeOffset at, string secret = FunctionalFixture.NotificationSecret)
    {
        var timestamp = at.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var signature = PaddleSignatureVerifier.Sign(secret, timestamp, Encoding.UTF8.GetBytes(body));

        return $"ts={timestamp};h1={Convert.ToHexStringLower(signature)}";
    }

    /// <summary>Posts <paramref name="body" />, signed at <paramref name="signedAt" />, as Paddle delivers it.</summary>
    public static Task<HttpResponseMessage> PostAsync(WebApiHost<Program> server, string body, DateTimeOffset signedAt,
        CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Route)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Paddle-Signature", Sign(body, signedAt));

        return server.Client.SendAsync(request, cancellationToken);
    }
}
