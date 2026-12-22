using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArturRios.Billing;
using ArturRios.Util.Test.Functional;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>
///     Moneta's side of the events: bodies shaped as Moneta's webhook deliveries (<c>id</c>, <c>type</c>,
///     <c>createdAt</c>, <c>data</c>), a subscription's metadata carrying the account's reference and its proof as the
///     checkout put them there, signed with the functional tests' secret as Standard Webhooks signs them, and posted to
///     the server's endpoint.
/// </summary>
public static class MonetaEvents
{
    public const string Route = "/api/billing/events";
    public const string CustomerId = "cus_functional_tests";

    public static readonly string SyncMonthly = FakeMoneta.PriceId("sync", "monthly");
    public static readonly string SyncPlusMonthly = FakeMoneta.PriceId("syncplus", "monthly");
    public static readonly string SyncProYearly = FakeMoneta.PriceId("syncpro", "yearly");

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web);

    public static string NewId(string prefix) => $"{prefix}_{Guid.NewGuid():N}";

    /// <summary>A delivery of <paramref name="type" /> with <paramref name="data" />, created at <paramref name="occurredAt" />.</summary>
    public static string Envelope(string type, object data, DateTimeOffset occurredAt, string? eventId = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = eventId ?? NewId("evt"),
            ["type"] = type,
            ["createdAt"] = occurredAt.UtcDateTime.ToString("O"),
            ["data"] = data
        }, s_json);

    /// <summary>A subscription, as the <c>subscription.*</c> events carry it, for the account <paramref name="accountId" />.</summary>
    public static Dictionary<string, object?> Subscription(string subscriptionId, Guid? accountId, string state = "Active",
        string? priceId = null, DateTimeOffset? periodEndsAt = null, bool cancelAtPeriodEnd = false) => new()
        {
            ["id"] = subscriptionId,
            ["customerId"] = CustomerId,
            ["priceId"] = priceId ?? SyncPlusMonthly,
            ["quantity"] = 1,
            ["state"] = state,
            ["currentPeriodEnd"] = periodEndsAt?.UtcDateTime.ToString("O"),
            ["cancelAtPeriodEnd"] = cancelAtPeriodEnd,
            ["metadata"] = accountId is { } id
                ? ReferenceProof.Fields(id.ToString("D"), FunctionalFixture.WebhookSecret, null)
                : null
        };

    /// <summary>The Standard Webhooks signature Moneta would send for <paramref name="body" />.</summary>
    public static string Sign(string eventId, string body, DateTimeOffset at,
        string secret = FunctionalFixture.WebhookSecret)
    {
        var key = Convert.FromBase64String(secret["whsec_".Length..]);
        var signed = $"{eventId}.{at.ToUnixTimeSeconds()}.{body}";

        return $"v1,{Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(signed)))}";
    }

    /// <summary>The request Moneta would send for <paramref name="body" />, signed at <paramref name="signedAt" />.</summary>
    public static HttpRequestMessage Request(string body, DateTimeOffset signedAt, string? secret = null,
        bool signed = true)
    {
        var eventId = EventIdOf(body) ?? NewId("msg");
        var request = new HttpRequestMessage(HttpMethod.Post, Route)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        if (signed)
        {
            request.Headers.Add("webhook-id", eventId);
            request.Headers.Add("webhook-timestamp", signedAt.ToUnixTimeSeconds().ToString());
            request.Headers.Add("webhook-signature",
                Sign(eventId, body, signedAt, secret ?? FunctionalFixture.WebhookSecret));
        }

        return request;
    }

    /// <summary>Posts <paramref name="body" />, signed at <paramref name="signedAt" />, as Moneta delivers it.</summary>
    public static Task<HttpResponseMessage> PostAsync(WebApiHost<Program> server, string body, DateTimeOffset signedAt,
        CancellationToken cancellationToken) =>
        server.Client.SendAsync(Request(body, signedAt), cancellationToken);

    private static string? EventIdOf(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);

            return document.RootElement.ValueKind == JsonValueKind.Object
                   && document.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                ? id.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
