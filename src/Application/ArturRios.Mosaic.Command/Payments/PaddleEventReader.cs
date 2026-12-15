using System.Globalization;
using System.Text.Json;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Shared.Payments;

namespace ArturRios.Mosaic.Command.Payments;

/// <summary>
///     What the server takes from a verified notification's body: the envelope it records, the event it applies, and the
///     account the checkout named.
/// </summary>
/// <param name="NotificationId"><c>notification_id</c>, by which it is recorded once.</param>
/// <param name="EventType"><c>event_type</c>.</param>
/// <param name="OccurredAt"><c>occurred_at</c>.</param>
/// <param name="Event">The event to apply; <see langword="null" /> for one the server only records.</param>
/// <param name="AccountId">
///     The account's public identifier in <c>data.custom_data</c> under <see cref="PaddleEventReader.AccountKey" />;
///     <see langword="null" /> when there is none, as in a refund.
/// </param>
public sealed record PaddleNotificationBody(
    string NotificationId,
    string EventType,
    DateTimeOffset OccurredAt,
    PaddleEvent? Event,
    Guid? AccountId);

/// <summary>
///     Reads a notification's body as Paddle Billing's webhook reference describes it (developer.paddle.com, webhooks:
///     subscriptions, transactions, adjustments): the envelope's <c>notification_id</c>, <c>event_type</c> and
///     <c>occurred_at</c>, and from <c>data</c> only the fields the server applies. Nothing read is logged (NFR-10).
/// </summary>
/// <remarks>
///     Subscription events of every kind are read alike; <c>transaction.completed</c> of a subscription and
///     <c>adjustment.created</c> and <c>.updated</c> too. Any other event, or one whose data lacks a field the server
///     needs, is recorded with nothing to apply: answering it with an error would only make Paddle send the same body
///     again.
/// </remarks>
public static class PaddleEventReader
{
    /// <summary>
    ///     The key of <c>custom_data</c> under which the checkout carries the account's public identifier (UC-72 step 2),
    ///     which Paddle copies to the transaction, the subscription and its later transactions.
    /// </summary>
    public const string AccountKey = PaddleCheckout.AccountKey;

    /// <summary>Paddle's identifiers and event types are short; anything longer is not one of them.</summary>
    public const int MaximumEnvelopeFieldLength = 200;

    /// <summary>Paddle's entity identifiers are a prefix and 26 characters: letters, digits and an underscore.</summary>
    private const int MaximumIdLength = 64;

    /// <summary>The body's envelope and event; <see langword="null" /> when it is not a notification at all.</summary>
    public static PaddleNotificationBody? Read(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object
                || Text(root, "notification_id", MaximumEnvelopeFieldLength) is not { } notificationId
                || Text(root, "event_type", MaximumEnvelopeFieldLength) is not { } eventType
                || Time(root, "occurred_at") is not { } occurredAt)
            {
                return null;
            }

            var data = root.TryGetProperty("data", out var value) && value.ValueKind == JsonValueKind.Object
                ? value
                : (JsonElement?)null;

            var paddleEvent = data is { } entity ? EventOf(eventType, occurredAt, entity) : null;
            var accountId = data is { } named ? AccountOf(named) : null;

            return new PaddleNotificationBody(notificationId, eventType, occurredAt, paddleEvent, accountId);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PaddleEvent? EventOf(string eventType, DateTimeOffset occurredAt, JsonElement data) => eventType switch
    {
        _ when eventType.StartsWith("subscription.", StringComparison.Ordinal) => SubscriptionOf(occurredAt, data),
        "transaction.completed" => TransactionOf(occurredAt, data),
        "adjustment.created" or "adjustment.updated" => AdjustmentOf(occurredAt, data),
        _ => null
    };

    private static PaddleSubscriptionEvent? SubscriptionOf(DateTimeOffset occurredAt, JsonElement data)
    {
        if (Id(data, "id") is not { } id || Text(data, "status", MaximumIdLength) is not { } status)
        {
            return null;
        }

        return new PaddleSubscriptionEvent(
            occurredAt,
            id,
            Id(data, "customer_id"),
            status,
            PriceOf(data),
            Child(data, "current_billing_period") is { } period ? Time(period, "ends_at") : null,
            Child(data, "scheduled_change") is { } change ? Text(change, "action", MaximumIdLength) : null,
            Time(data, "canceled_at"),
            Time(data, "paused_at"),
            Time(data, "first_billed_at"),
            Id(data, "transaction_id"));
    }

    private static PaddleTransactionEvent? TransactionOf(DateTimeOffset occurredAt, JsonElement data)
    {
        if (Id(data, "id") is not { } id || Id(data, "subscription_id") is not { } subscriptionId)
        {
            return null;
        }

        return new PaddleTransactionEvent(
            occurredAt,
            id,
            subscriptionId,
            Id(data, "customer_id"),
            Text(data, "origin", MaximumIdLength),
            Time(data, "billed_at") ?? occurredAt,
            PriceOf(data),
            Child(data, "billing_period") is { } period ? Time(period, "ends_at") : null,
            PaymentMethodOf(data));
    }

    private static PaddleAdjustmentEvent? AdjustmentOf(DateTimeOffset occurredAt, JsonElement data)
    {
        if (Text(data, "action", MaximumIdLength) is not { } action
            || Text(data, "status", MaximumIdLength) is not { } status
            || Id(data, "transaction_id") is not { } transactionId
            || Id(data, "subscription_id") is not { } subscriptionId)
        {
            return null;
        }

        return new PaddleAdjustmentEvent(occurredAt, action, Text(data, "type", MaximumIdLength), status, transactionId,
            subscriptionId, Time(data, "created_at") ?? occurredAt);
    }

    /// <summary>The price of the active item, or of the first item when none says it is active.</summary>
    private static string? PriceOf(JsonElement data)
    {
        if (!data.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        JsonElement? chosen = null;

        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (Text(item, "status", MaximumIdLength) == "active")
            {
                chosen = item;

                break;
            }

            chosen ??= item;
        }

        return chosen is { } found && Child(found, "price") is { } price ? Text(price, "id", MaximumIdLength) : null;
    }

    /// <summary>The method of the captured payment, if one was.</summary>
    private static string? PaymentMethodOf(JsonElement data)
    {
        if (!data.TryGetProperty("payments", out var payments) || payments.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var payment in payments.EnumerateArray())
        {
            if (payment.ValueKind == JsonValueKind.Object && Text(payment, "status", MaximumIdLength) == "captured"
                                                          && Child(payment, "method_details") is { } details)
            {
                return Text(details, "type", MaximumIdLength);
            }
        }

        return null;
    }

    private static Guid? AccountOf(JsonElement data) =>
        Child(data, "custom_data") is { } custom && Text(custom, AccountKey, MaximumIdLength) is { } text
                                                 && Guid.TryParse(text, out var id)
            ? id
            : null;

    private static JsonElement? Child(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var child) && child.ValueKind == JsonValueKind.Object ? child : null;

    private static string? Text(JsonElement parent, string name, int maximumLength)
    {
        if (!parent.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = property.GetString()!.Trim();

        return value.Length is > 0 && value.Length <= maximumLength ? value : null;
    }

    /// <summary>One of Paddle's identifiers: letters, digits and underscores, as <c>sub_01hv…</c>.</summary>
    private static string? Id(JsonElement parent, string name) =>
        Text(parent, name, MaximumIdLength) is { } value && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            ? value
            : null;

    private static DateTimeOffset? Time(JsonElement parent, string name) =>
        Text(parent, name, MaximumIdLength) is { } value
        && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time.ToUniversalTime()
            : null;
}
