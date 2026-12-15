using System.Net;
using ArturRios.Mosaic.Infrastructure.Paddle;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.Logging.Abstractions;

namespace ArturRios.Mosaic.Infrastructure.Tests.Paddle;

/// <summary>Changing a subscription's price, and previewing it, through <see cref="PaddleClient" /> (UC-73).</summary>
public class PaddleClientUpdateTests
{
    private const string SubscriptionId = "sub_01hv8x29kz0t586xy6zn1a62ny";
    private const string PriceId = "pri_01hv8x5c0zv4qjyq3h3qj6q1zq";

    private static readonly DateTimeOffset s_renewal = new(2027, 1, 12, 9, 30, 0, TimeSpan.Zero);

    private static PaddleClient Client(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://sandbox-api.paddle.com/") },
            NullLogger<PaddleClient>.Instance);

    private static string Error(string code) =>
        $$$"""{"error":{"type":"request_error","code":"{{{code}}}","detail":"d","documentation_url":"u"},"meta":{"request_id":"r"}}""";

    [UnitFact]
    public async Task GivenAnUpgrade_WhenTheItemsAreChanged_ThenPaddleIsAskedToChargeTheDifferenceNowOrChangeNothing()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"data":{"id":"sub_01hv8x29kz0t586xy6zn1a62ny","status":"active","updated_at":"2026-12-15T10:00:00.123456Z"}}""");

        // Act
        var update = await Client(handler).ChangeItemsAsync(
            new PaddleItemsChange(SubscriptionId, PriceId, PaddleBilling.ProratedImmediately),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(PaddleUpdateOutcome.Updated, update.Outcome);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero).AddTicks(1234560), update.UpdatedAt);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal(new Uri($"https://sandbox-api.paddle.com/subscriptions/{SubscriptionId}"), request.RequestUri);
        Assert.Equal(
            $$$"""{"items":[{"price_id":"{{{PriceId}}}","quantity":1}],"proration_billing_mode":"prorated_immediately","on_payment_failure":"prevent_change"}""",
            Assert.Single(handler.RequestBodies));
    }

    [UnitFact]
    public async Task GivenAChangeOfPeriodForTheRenewal_WhenTheItemsAreChanged_ThenNothingIsBilledAndTheRenewalIsKept()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK, """{"data":{"updated_at":"2026-12-15T10:00:00Z"}}""");

        // Act
        var update = await Client(handler).ChangeItemsAsync(
            new PaddleItemsChange(SubscriptionId, PriceId, PaddleBilling.DoNotBill, s_renewal),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(PaddleUpdateOutcome.Updated, update.Outcome);
        Assert.Equal(
            $$$"""{"items":[{"price_id":"{{{PriceId}}}","quantity":1}],"proration_billing_mode":"do_not_bill","next_billed_at":"2027-01-12T09:30:00Z"}""",
            Assert.Single(handler.RequestBodies));
    }

    [UnitTheory]
    [InlineData(HttpStatusCode.BadRequest, "subscription_payment_declined", PaddleUpdateOutcome.PaymentDeclined)]
    [InlineData(HttpStatusCode.BadRequest, "subscription_update_when_past_due", PaddleUpdateOutcome.PastDue)]
    [InlineData(HttpStatusCode.BadRequest, "subscription_locked_pending_changes", PaddleUpdateOutcome.Cancelled)]
    [InlineData(HttpStatusCode.BadRequest, "subscription_update_when_canceled", PaddleUpdateOutcome.Cancelled)]
    [InlineData(HttpStatusCode.BadRequest, "subscription_is_canceled_action_invalid", PaddleUpdateOutcome.Cancelled)]
    [InlineData(HttpStatusCode.Conflict, "subscription_locked_renewal", PaddleUpdateOutcome.RenewalLocked)]
    [InlineData(HttpStatusCode.Conflict, "subscription_locked_processing", PaddleUpdateOutcome.RenewalLocked)]
    [InlineData(HttpStatusCode.Conflict, "subscription_next_billed_at_too_soon", PaddleUpdateOutcome.RenewalLocked)]
    [InlineData(HttpStatusCode.BadRequest, "invalid_field", PaddleUpdateOutcome.Refused)]
    [InlineData(HttpStatusCode.NotFound, "not_found", PaddleUpdateOutcome.Refused)]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_malformed", PaddleUpdateOutcome.Unavailable)]
    [InlineData(HttpStatusCode.Forbidden, "forbidden", PaddleUpdateOutcome.Unavailable)]
    [InlineData(HttpStatusCode.TooManyRequests, "too_many_requests", PaddleUpdateOutcome.Unavailable)]
    [InlineData(HttpStatusCode.InternalServerError, "internal_error", PaddleUpdateOutcome.Unavailable)]
    public async Task GivenPaddlesRefusal_WhenTheItemsAreChanged_ThenItIsToldByItsCode(HttpStatusCode status,
        string code, PaddleUpdateOutcome expected)
    {
        // Arrange
        var handler = new StubHandler(status, Error(code));

        // Act
        var update = await Client(handler).ChangeItemsAsync(
            new PaddleItemsChange(SubscriptionId, PriceId, PaddleBilling.ProratedImmediately),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expected, update.Outcome);
        Assert.Null(update.UpdatedAt);
        Assert.Equal(expected is not (PaddleUpdateOutcome.Updated or PaddleUpdateOutcome.Unavailable), update.Refused);
    }

    [UnitTheory]
    [InlineData(HttpStatusCode.BadRequest, "")]
    [InlineData(HttpStatusCode.BadRequest, "not json")]
    [InlineData(HttpStatusCode.OK, "not json")]
    public async Task GivenAnAnswerThatCannotBeRead_WhenTheItemsAreChanged_ThenItIsToldAsAnswered(HttpStatusCode status,
        string body)
    {
        // Arrange
        var handler = new StubHandler(status, body);

        // Act
        var update = await Client(handler).ChangeItemsAsync(
            new PaddleItemsChange(SubscriptionId, PriceId, PaddleBilling.DoNotBill),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(status == HttpStatusCode.OK ? PaddleUpdateOutcome.Updated : PaddleUpdateOutcome.Refused,
            update.Outcome);
        Assert.Null(update.UpdatedAt);
    }

    [UnitFact]
    public async Task GivenPaddleUnreachable_WhenTheItemsAreChanged_ThenItIsUnavailable()
    {
        // Arrange
        var handler = StubHandler.Throwing(new HttpRequestException("Name or service not known"));

        // Act
        var update = await Client(handler).ChangeItemsAsync(
            new PaddleItemsChange(SubscriptionId, PriceId, PaddleBilling.ProratedImmediately),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(PaddleUpdateOutcome.Unavailable, update.Outcome);
        Assert.False(update.Refused);
    }

    [UnitTheory]
    [InlineData("txn_01hv8wptq8987qeep44cyrewp9")]
    [InlineData("../transactions")]
    [InlineData("")]
    public async Task GivenAnIdentifierThatIsNotPaddles_WhenTheItemsAreChanged_ThenPaddleIsNotAsked(string id)
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK, "{}");

        // Act
        var update = await Client(handler).ChangeItemsAsync(
            new PaddleItemsChange(id, PriceId, PaddleBilling.DoNotBill), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(PaddleUpdateOutcome.Refused, update.Outcome);
        Assert.Empty(handler.Requests);
    }

    private const string ImmediatePreview = """
        {"data":{"id":"sub_01hv8x29kz0t586xy6zn1a62ny","currency_code":"USD","next_billed_at":"2027-01-12T09:30:00Z",
        "update_summary":{"credit":{"amount":"533","currency_code":"USD"},"charge":{"amount":"1000","currency_code":"USD"},
        "result":{"action":"charge","amount":"467","currency_code":"USD"}},
        "recurring_transaction_details":{"totals":{"subtotal":"1500","tax":"0","total":"1500","grand_total":"1500","currency_code":"USD"}}}}
        """;

    [UnitFact]
    public async Task GivenAnUpgrade_WhenItIsPreviewed_ThenTheChargeNowAndTheRenewalComeFromPaddle()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK, ImmediatePreview);

        // Act
        var preview = await Client(handler).PreviewItemsChangeAsync(
            new PaddleItemsChange(SubscriptionId, PriceId, PaddleBilling.ProratedImmediately),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(PaddleUpdateOutcome.Updated, preview.Outcome);
        Assert.Equal(new PaddleAmount(467, "USD"), preview.ChargeNow);
        Assert.Equal(new PaddleAmount(1500, "USD"), preview.Renewal);
        Assert.Equal(s_renewal, preview.RenewsAt);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal(new Uri($"https://sandbox-api.paddle.com/subscriptions/{SubscriptionId}/preview"),
            request.RequestUri);
    }

    [UnitFact]
    public async Task GivenAChangeForTheRenewal_WhenItIsPreviewed_ThenNothingIsChargedNowAndTheRenewalIsInItsCurrency()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK, """
            {"data":{"currency_code":"BRL","next_billed_at":"2027-01-12T09:30:00Z",
            "update_summary":{"credit":{"amount":"0","currency_code":"BRL"},"charge":{"amount":"0","currency_code":"BRL"},
            "result":{"action":"charge","amount":"0","currency_code":"BRL"}},
            "recurring_transaction_details":{"totals":{"grand_total":"1990"}}}}
            """);

        // Act
        var preview = await Client(handler).PreviewItemsChangeAsync(
            new PaddleItemsChange(SubscriptionId, PriceId, PaddleBilling.DoNotBill, s_renewal),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(PaddleUpdateOutcome.Updated, preview.Outcome);
        Assert.Null(preview.ChargeNow);
        Assert.Equal(new PaddleAmount(1990, "BRL"), preview.Renewal);
        Assert.Equal(
            $$$"""{"items":[{"price_id":"{{{PriceId}}}","quantity":1}],"proration_billing_mode":"do_not_bill","next_billed_at":"2027-01-12T09:30:00Z"}""",
            Assert.Single(handler.RequestBodies));
    }

    [UnitTheory]
    [InlineData("""{"data":{"update_summary":{"result":{"action":"credit","amount":"300","currency_code":"USD"}}}}""")]
    [InlineData("""{"data":{"update_summary":{"result":{"action":"charge","amount":"lots","currency_code":"USD"}}}}""")]
    [InlineData("""{"data":{"update_summary":null,"recurring_transaction_details":{"totals":{"grand_total":"x"}}}}""")]
    [InlineData("""{"data":[]}""")]
    public async Task GivenAPreviewWithoutUsableAmounts_WhenItIsRead_ThenThoseAmountsAreNone(string body)
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK, body);

        // Act
        var preview = await Client(handler).PreviewItemsChangeAsync(
            new PaddleItemsChange(SubscriptionId, PriceId, PaddleBilling.ProratedImmediately),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(preview.ChargeNow);
        Assert.Null(preview.Renewal);
        Assert.Null(preview.RenewsAt);
    }

    [UnitTheory]
    [InlineData(HttpStatusCode.BadRequest, "subscription_update_when_past_due", PaddleUpdateOutcome.PastDue)]
    [InlineData(HttpStatusCode.InternalServerError, "internal_error", PaddleUpdateOutcome.Unavailable)]
    public async Task GivenPaddlesRefusal_WhenAChangeIsPreviewed_ThenItIsToldByItsCode(HttpStatusCode status,
        string code, PaddleUpdateOutcome expected)
    {
        // Arrange
        var handler = new StubHandler(status, Error(code));

        // Act
        var preview = await Client(handler).PreviewItemsChangeAsync(
            new PaddleItemsChange(SubscriptionId, PriceId, PaddleBilling.ProratedImmediately),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expected, preview.Outcome);
        Assert.Null(preview.ChargeNow);
    }

    [UnitFact]
    public async Task GivenPaddleUnreachable_WhenAChangeIsPreviewed_ThenItIsUnavailable()
    {
        // Arrange
        var handler = StubHandler.Throwing(new TaskCanceledException());

        // Act
        var preview = await Client(handler).PreviewItemsChangeAsync(
            new PaddleItemsChange(SubscriptionId, PriceId, PaddleBilling.ProratedImmediately),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(PaddleUpdateOutcome.Unavailable, preview.Outcome);
    }
}
