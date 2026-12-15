using System.Text;
using ArturRios.Mosaic.Command.Payments;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Payments;

/// <summary>Bodies shaped as Paddle Billing's webhook reference shows them, trimmed to the fields that matter.</summary>
public class PaddleEventReaderTests
{
    private static readonly Guid s_account = Guid.Parse("6d0b1e1e-4a6f-4c3e-9b1a-2f0c5d7e8a90");

    private static byte[] Envelope(string type, string data, string occurredAt = "2026-12-15T11:00:00.123456Z") =>
        Encoding.UTF8.GetBytes($$"""
            {"event_id":"evt_01hv8x2acma2gz0cdr4h0b4vb9","event_type":"{{type}}","occurred_at":"{{occurredAt}}","notification_id":"ntf_01hv8x2af8m1k3zy4ekq8vmpzn","data":{{data}}}
            """);

    private static readonly string s_accountData = "{\"mosaic_account_id\":\"" + s_account + "\"}";

    private static string SubscriptionData(string status = "active", string customData = "",
        string scheduledChange = "null") => $$$"""
        {"id":"sub_01hv8x29kz0t586xy6zn1a62ny","status":"{{{status}}}","customer_id":"ctm_01hv6y1jedq4p1n0yqn5ba3ky4",
         "transaction_id":"txn_01hv8wptq8987qeep44cyrewp9","first_billed_at":"2026-12-12T10:00:00Z",
         "canceled_at":{{{(status == "canceled" ? "\"2026-12-15T10:59:00Z\"" : "null")}}},"paused_at":null,
         "current_billing_period":{"starts_at":"2026-12-12T10:00:00Z","ends_at":"2027-01-12T10:00:00Z"},
         "scheduled_change":{{{scheduledChange}}},
         "items":[{"status":"inactive","price":{"id":"pri_old"}},{"status":"active","price":{"id":"pri_syncplus_monthly","billing_cycle":{"interval":"month","frequency":1}} }],
         "custom_data":{{{(customData.Length == 0 ? s_accountData : customData)}}} }
        """;

    private const string TransactionData = """
        {"id":"txn_01hv8wptq8987qeep44cyrewp9","status":"completed","subscription_id":"sub_01hv8x29kz0t586xy6zn1a62ny",
         "customer_id":"ctm_01hv6y1jedq4p1n0yqn5ba3ky4","origin":"web","billed_at":"2026-12-12T10:00:00Z",
         "billing_period":{"starts_at":"2026-12-12T10:00:00Z","ends_at":"2027-01-12T10:00:00Z"},
         "items":[{"price":{"id":"pri_syncplus_monthly"},"quantity":1}],
         "payments":[{"status":"error","method_details":{"type":"card"}},{"status":"captured","method_details":{"type":"pix"}}],
         "custom_data":{"mosaic_account_id":"6d0b1e1e-4a6f-4c3e-9b1a-2f0c5d7e8a90"}}
        """;

    private const string AdjustmentData = """
        {"id":"adj_01hvgf2s84dr6reszzg29zbvcm","action":"refund","type":"full","status":"approved",
         "transaction_id":"txn_01hv8wptq8987qeep44cyrewp9","subscription_id":"sub_01hv8x29kz0t586xy6zn1a62ny",
         "customer_id":"ctm_01hv6y1jedq4p1n0yqn5ba3ky4","created_at":"2026-12-14T08:48:20.595926Z",
         "totals":{"total":"1990","currency_code":"BRL"}}
        """;

    [UnitFact]
    public void GivenASubscriptionEvent_WhenRead_ThenItsEnvelopeSubscriptionActivePriceAndAccountAreTaken()
    {
        // Act
        var read = PaddleEventReader.Read(Envelope("subscription.created", SubscriptionData()));

        // Assert
        Assert.NotNull(read);
        Assert.Equal("ntf_01hv8x2af8m1k3zy4ekq8vmpzn", read.NotificationId);
        Assert.Equal("subscription.created", read.EventType);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 11, 0, 0, TimeSpan.Zero).AddTicks(1234560), read.OccurredAt);
        Assert.Equal(s_account, read.AccountId);
        var subscription = Assert.IsType<PaddleSubscriptionEvent>(read.Event);
        Assert.Equal(read.OccurredAt, subscription.OccurredAt);
        Assert.Equal("sub_01hv8x29kz0t586xy6zn1a62ny", subscription.SubscriptionId);
        Assert.Equal("ctm_01hv6y1jedq4p1n0yqn5ba3ky4", subscription.CustomerId);
        Assert.Equal("active", subscription.Status);
        Assert.Equal("pri_syncplus_monthly", subscription.PriceId);
        Assert.Equal(new DateTimeOffset(2027, 1, 12, 10, 0, 0, TimeSpan.Zero), subscription.PeriodEndsAt);
        Assert.Null(subscription.ScheduledAction);
        Assert.Null(subscription.CanceledAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero), subscription.FirstBilledAt);
        Assert.Equal("txn_01hv8wptq8987qeep44cyrewp9", subscription.TransactionId);
    }

    [UnitFact]
    public void GivenACancellationScheduled_WhenRead_ThenItsActionIsTaken()
    {
        // Act
        var read = PaddleEventReader.Read(Envelope("subscription.updated",
            SubscriptionData(scheduledChange: """{"action":"cancel","effective_at":"2027-01-12T10:00:00Z","resume_at":null}""")));

        // Assert
        Assert.Equal("cancel", Assert.IsType<PaddleSubscriptionEvent>(read!.Event).ScheduledAction);
    }

    [UnitFact]
    public void GivenACanceledSubscription_WhenRead_ThenItsCancellationTimeIsTaken()
    {
        // Act
        var read = PaddleEventReader.Read(Envelope("subscription.canceled", SubscriptionData("canceled")));

        // Assert
        var subscription = Assert.IsType<PaddleSubscriptionEvent>(read!.Event);
        Assert.Equal("canceled", subscription.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 10, 59, 0, TimeSpan.Zero), subscription.CanceledAt);
    }

    [UnitTheory]
    [InlineData("null")]
    [InlineData("""{"other":"value"}""")]
    [InlineData("""{"mosaic_account_id":"not-a-guid"}""")]
    [InlineData("""{"mosaic_account_id":42}""")]
    public void GivenNoAccountInTheCustomData_WhenRead_ThenTheEventIsReadWithoutAnAccount(string customData)
    {
        // Act
        var read = PaddleEventReader.Read(Envelope("subscription.updated", SubscriptionData(customData: customData)));

        // Assert
        Assert.Null(read!.AccountId);
        Assert.IsType<PaddleSubscriptionEvent>(read.Event);
    }

    [UnitFact]
    public void GivenACompletedTransaction_WhenRead_ThenItsPaymentAndTheCapturedPaymentsMethodAreTaken()
    {
        // Act
        var read = PaddleEventReader.Read(Envelope("transaction.completed", TransactionData));

        // Assert
        Assert.Equal(s_account, read!.AccountId);
        var transaction = Assert.IsType<PaddleTransactionEvent>(read.Event);
        Assert.Equal("txn_01hv8wptq8987qeep44cyrewp9", transaction.TransactionId);
        Assert.Equal("sub_01hv8x29kz0t586xy6zn1a62ny", transaction.SubscriptionId);
        Assert.Equal("web", transaction.Origin);
        Assert.True(transaction.IsCheckout);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero), transaction.BilledAt);
        Assert.Equal("pri_syncplus_monthly", transaction.PriceId);
        Assert.Equal(new DateTimeOffset(2027, 1, 12, 10, 0, 0, TimeSpan.Zero), transaction.PeriodEndsAt);
        Assert.Equal("pix", transaction.PaymentMethod);
    }

    [UnitFact]
    public void GivenATransactionOfNoSubscription_WhenRead_ThenThereIsNothingToApply()
    {
        // Act
        var read = PaddleEventReader.Read(Envelope("transaction.completed",
            TransactionData.Replace("\"subscription_id\":\"sub_01hv8x29kz0t586xy6zn1a62ny\"", "\"subscription_id\":null")));

        // Assert
        Assert.NotNull(read);
        Assert.Null(read.Event);
    }

    [UnitTheory]
    [InlineData("adjustment.created")]
    [InlineData("adjustment.updated")]
    public void GivenARefund_WhenRead_ThenItsActionTypeStatusTransactionAndTimeAreTaken(string type)
    {
        // Act
        var read = PaddleEventReader.Read(Envelope(type, AdjustmentData));

        // Assert
        Assert.Null(read!.AccountId);
        var adjustment = Assert.IsType<PaddleAdjustmentEvent>(read.Event);
        Assert.True(adjustment.IsApprovedFullRefund);
        Assert.Equal("txn_01hv8wptq8987qeep44cyrewp9", adjustment.TransactionId);
        Assert.Equal("sub_01hv8x29kz0t586xy6zn1a62ny", adjustment.SubscriptionId);
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 8, 48, 20, TimeSpan.Zero).AddTicks(5959260), adjustment.CreatedAt);
    }

    [UnitTheory]
    [InlineData("transaction.created")]
    [InlineData("customer.updated")]
    [InlineData("transaction.paid")]
    public void GivenAnEventTheServerDoesNotApply_WhenRead_ThenItIsRecordedWithNothingToApply(string type)
    {
        // Act
        var read = PaddleEventReader.Read(Envelope(type, TransactionData));

        // Assert
        Assert.NotNull(read);
        Assert.Null(read.Event);
    }

    [UnitTheory]
    [InlineData("""{"status":"active"}""")]
    [InlineData("""{"id":"sub_01hv8x29kz0t586xy6zn1a62ny"}""")]
    [InlineData("""{"id":"sub with spaces","status":"active"}""")]
    [InlineData("\"not an object\"")]
    public void GivenSubscriptionDataWithoutWhatItNeeds_WhenRead_ThenThereIsNothingToApply(string data)
    {
        // Act
        var read = PaddleEventReader.Read(Envelope("subscription.updated", data));

        // Assert
        Assert.NotNull(read);
        Assert.Null(read.Event);
    }

    [UnitTheory]
    [InlineData("not json")]
    [InlineData("""{"event_type":"subscription.created","occurred_at":"2026-12-03T11:59:58Z"}""")]
    [InlineData("""{"notification_id":"ntf_01","event_type":"subscription.created","occurred_at":"yesterday"}""")]
    public void GivenABodyWithoutItsEnvelope_WhenRead_ThenItIsNotANotification(string body)
    {
        // Act
        var read = PaddleEventReader.Read(Encoding.UTF8.GetBytes(body));

        // Assert
        Assert.Null(read);
    }
}
