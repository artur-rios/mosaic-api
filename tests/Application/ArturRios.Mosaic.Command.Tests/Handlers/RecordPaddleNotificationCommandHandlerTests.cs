using System.Text;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Logging;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class RecordPaddleNotificationCommandHandlerTests
{
    private const string Signature = "ts=1;h1=signature";
    private const string SubscriptionId = "sub_01hv8x29kz0t586xy6zn1a62ny";
    private const string FirstTransactionId = "txn_01hv8wptq8987qeep44cyrewp9";
    private const string SyncPlusMonthly = "pri_syncplus_monthly";

    private static readonly DateTimeOffset s_now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeVerifier _verifier = new();
    private readonly AsyncFakeRepository<PaddleNotification, long> _notifications = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly RecordingUnitOfWork _unitOfWork = new();
    private readonly Mock<ILiveConnections> _liveConnections = new();
    private readonly Mock<ISubscriptionCanceller> _canceller = new();
    private readonly FakeTimeProvider _clock = new(s_now);
    private readonly RecordingLoggerProvider _logs = new();

    private readonly PaddlePrices _prices = new(new Dictionary<string, PlanChoice>
    {
        [SyncPlusMonthly] = new(Plan.SyncPlus, BillingPeriod.Monthly)
    });

    public RecordPaddleNotificationCommandHandlerTests() =>
        _canceller.Setup(canceller => canceller.CancelAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

    private RecordPaddleNotificationCommandHandler CreateHandler(IAsyncRepository<PaddleNotification, long>? repository = null,
        IAsyncRepository<Subscription, long>? subscriptions = null) =>
        new(_verifier, repository ?? _notifications, subscriptions ?? _subscriptions, _accounts, _unitOfWork, _prices,
            SubscriptionSettings.Default, _liveConnections.Object, _canceller.Object, _clock,
            new LoggerFactory([_logs]).CreateLogger<RecordPaddleNotificationCommandHandler>());

    private static RecordPaddleNotificationCommand CommandFor(string body) => new()
    {
        RawBody = Encoding.UTF8.GetBytes(body),
        Signature = Signature
    };

    private static string Notification(string id = "ntf_01", string type = "subscription.created",
        string occurredAt = "2026-12-03T11:59:58.123456Z") =>
        $$$"""{"event_id":"evt_01","event_type":"{{{type}}}","occurred_at":"{{{occurredAt}}}","notification_id":"{{{id}}}","data":{"id":"sub_01"}}""";

    private static string SubscriptionNotification(Guid? accountId, string id = "ntf_sub", string type = "subscription.created",
        string status = "active", string price = SyncPlusMonthly, string occurredAt = "2026-12-03T11:59:58Z") =>
        $$$"""
        {"event_id":"evt_01","event_type":"{{{type}}}","occurred_at":"{{{occurredAt}}}","notification_id":"{{{id}}}",
         "data":{"id":"{{{SubscriptionId}}}","status":"{{{status}}}","customer_id":"ctm_01",
           "transaction_id":"{{{FirstTransactionId}}}","first_billed_at":"2026-12-03T11:59:50Z",
           "current_billing_period":{"starts_at":"2026-12-03T11:59:50Z","ends_at":"2027-01-03T11:59:50Z"},
           "items":[{"status":"active","price":{"id":"{{{price}}}"}}],
           "custom_data":{{{(accountId is { } account ? $"{{\"mosaic_account_id\":\"{account}\"}}" : "null")}}} }}
        """;

    private static string RefundNotification(string id = "ntf_refund", string createdAt = "2026-12-03T11:59:59Z") =>
        $$$"""
        {"event_id":"evt_02","event_type":"adjustment.created","occurred_at":"2026-12-03T11:59:59Z","notification_id":"{{{id}}}",
         "data":{"id":"adj_01","action":"refund","type":"full","status":"approved","transaction_id":"{{{FirstTransactionId}}}",
           "subscription_id":"{{{SubscriptionId}}}","created_at":"{{{createdAt}}}"}}
        """;

    private async Task<Account> AccountAsync()
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-10));
        await _accounts.CreateAsync(account, TestContext.Current.CancellationToken);

        return account;
    }

    private void SignatureIs(PaddleSignatureCheck check) => _verifier.Answer = check;

    /// <summary>A verifier that answers what it is told and remembers what it was given (Moq cannot take a span).</summary>
    private sealed class FakeVerifier : IPaddleSignatureVerifier
    {
        public PaddleSignatureCheck Answer { get; set; } = PaddleSignatureCheck.Valid;

        public string? Header { get; private set; }

        public byte[]? Body { get; private set; }

        public PaddleSignatureCheck Verify(string? signatureHeader, ReadOnlySpan<byte> rawBody)
        {
            Header = signatureHeader;
            Body = rawBody.ToArray();

            return Answer;
        }
    }

    [UnitFact]
    public async Task GivenAValidNotification_WhenHandled_ThenItIsRecordedOnceWithItsIdentifiersAndTheClock()
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Valid);

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(Notification()));

        // Assert
        Assert.True(output.Success);
        Assert.Equal(PaddleNotificationMessages.Recorded, Assert.Single(output.Messages));
        var recorded = Assert.Single(_notifications.Query());
        Assert.Equal("ntf_01", recorded.NotificationId);
        Assert.Equal("subscription.created", recorded.EventType);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 11, 59, 58, TimeSpan.Zero).AddTicks(1234560), recorded.OccurredAt);
        Assert.Equal(s_now, recorded.ProcessedAt);
    }

    [UnitFact]
    public async Task GivenANotificationAlreadyRecorded_WhenHandledAgain_ThenItSucceedsWithoutASecondRecord()
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Valid);
        var handler = CreateHandler();
        await handler.HandleAsync(CommandFor(Notification()));

        // Act
        var output = await handler.HandleAsync(CommandFor(Notification()));

        // Assert
        Assert.True(output.Success);
        Assert.Equal(PaddleNotificationMessages.AlreadyRecorded, Assert.Single(output.Messages));
        Assert.Single(_notifications.Query());
    }

    [UnitTheory]
    [InlineData(PaddleSignatureCheck.Missing)]
    [InlineData(PaddleSignatureCheck.Malformed)]
    [InlineData(PaddleSignatureCheck.Mismatch)]
    [InlineData(PaddleSignatureCheck.Stale)]
    public async Task GivenASignatureThatDoesNotVerify_WhenHandled_ThenItIsRefusedAndNothingIsRecorded(
        PaddleSignatureCheck check)
    {
        // Arrange
        SignatureIs(check);

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(Notification()));

        // Assert
        Assert.False(output.Success);
        Assert.Equal(PaddleNotificationMessages.SignatureRejected, Assert.Single(output.Errors));
        Assert.Empty(_notifications.Query());
    }

    [UnitFact]
    public async Task GivenAnUnreadableBodyWithABadSignature_WhenHandled_ThenTheSignatureIsWhatIsRefused()
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Mismatch);

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor("not json at all"));

        // Assert
        Assert.Equal(PaddleNotificationMessages.SignatureRejected, Assert.Single(output.Errors));
    }

    [UnitFact]
    public async Task GivenAVerifiedNotification_WhenHandled_ThenTheVerifierIsGivenTheExactBytesAndHeader()
    {
        // Arrange
        var body = Notification();
        SignatureIs(PaddleSignatureCheck.Valid);

        // Act
        await CreateHandler().HandleAsync(CommandFor(body));

        // Assert
        Assert.Equal(Signature, _verifier.Header);
        Assert.Equal(Encoding.UTF8.GetBytes(body), _verifier.Body);
    }

    [UnitTheory]
    [InlineData("not json at all")]
    [InlineData("[1,2,3]")]
    [InlineData("""{"event_type":"subscription.created","occurred_at":"2026-12-03T11:59:58Z"}""")]
    [InlineData("""{"notification_id":"ntf_01","occurred_at":"2026-12-03T11:59:58Z"}""")]
    [InlineData("""{"notification_id":"ntf_01","event_type":"subscription.created"}""")]
    [InlineData("""{"notification_id":"ntf_01","event_type":"subscription.created","occurred_at":"yesterday"}""")]
    [InlineData("""{"notification_id":42,"event_type":"subscription.created","occurred_at":"2026-12-03T11:59:58Z"}""")]
    [InlineData("""{"notification_id":"  ","event_type":"subscription.created","occurred_at":"2026-12-03T11:59:58Z"}""")]
    public async Task GivenASignedBodyWithoutTheFieldsItNeeds_WhenHandled_ThenItIsRefusedAsMalformed(string body)
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Valid);

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(body));

        // Assert
        Assert.Equal(PaddleNotificationMessages.Malformed, Assert.Single(output.Errors));
        Assert.Empty(_notifications.Query());
    }

    [UnitFact]
    public async Task GivenAnIdentifierLongerThanPaddleUses_WhenHandled_ThenItIsRefusedAsMalformed()
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Valid);

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(Notification(id: new string('n', 201))));

        // Assert
        Assert.Equal(PaddleNotificationMessages.Malformed, Assert.Single(output.Errors));
    }

    [UnitFact]
    public async Task GivenARaceTheOtherDeliveryWon_WhenTheInsertHitsTheUniqueIndex_ThenItSucceedsAsAlreadyRecorded()
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Valid);
        var repository = RepositoryWhoseInsertFailsWith(RelationalErrors.UniqueViolationMessage);

        // Act
        var output = await CreateHandler(repository).HandleAsync(CommandFor(Notification()));

        // Assert
        Assert.True(output.Success);
        Assert.Equal(PaddleNotificationMessages.AlreadyRecorded, Assert.Single(output.Messages));
    }

    [UnitFact]
    public async Task GivenTheDatabaseFails_WhenTheNotificationIsInserted_ThenItIsNotRecordedAndPaddleIsToldToRetry()
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Valid);
        var repository = RepositoryWhoseInsertFailsWith("The database is unavailable.");

        // Act
        var output = await CreateHandler(repository).HandleAsync(CommandFor(Notification()));

        // Assert
        Assert.False(output.Success);
        Assert.Equal(PaddleNotificationMessages.NotRecorded, Assert.Single(output.Errors));
    }

    [UnitFact]
    public async Task GivenASecondPaidSubscriptionForALiveOne_WhenHandled_ThenNothingChangesAndTheOwnerIsWarnedWithBothIds()
    {
        // Arrange
        const string duplicate = "sub_01hv8x29kz0t586xy6zn1a6zzz";
        var account = await AccountAsync();
        await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(account.PublicId)));
        var second = SubscriptionNotification(account.PublicId, id: "ntf_second", occurredAt: "2026-12-03T11:59:59Z")
            .Replace($"\"id\":\"{SubscriptionId}\"", $"\"id\":\"{duplicate}\"", StringComparison.Ordinal);

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(second));

        // Assert
        Assert.True(output.Success);
        Assert.Equal(SubscriptionId, Assert.Single(_subscriptions.Query()).PaddleSubscriptionId);
        var warning = Assert.Single(_logs.Entries, entry => entry.Level == LogLevel.Warning
                                                            && entry.ToString().Contains(duplicate, StringComparison.Ordinal));
        Assert.Contains(SubscriptionId, warning.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(account.PublicId.ToString(), warning.ToString(), StringComparison.Ordinal);
    }

    [UnitFact]
    public async Task GivenACheckoutsSubscriptionCreated_WhenHandled_ThenTheAccountHasItActiveAndItsDevicesAreTold()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(account.PublicId)));

        // Assert
        Assert.True(output.Success);
        Assert.Equal(PaddleNotificationMessages.Recorded, Assert.Single(output.Messages));
        Assert.Single(_notifications.Query());
        var subscription = Assert.Single(_subscriptions.Query());
        Assert.Equal(account.Id, subscription.AccountId);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Equal(SubscriptionId, subscription.PaddleSubscriptionId);
        _liveConnections.Verify(live => live.SubscriptionChangedAsync(account.PublicId,
            It.Is<SubscriptionView>(view => view.Plan == "SyncPlus" && view.Status == "Active" && view.Active
                                            && view.Period == "Monthly" && view.ScheduledChange == null),
            It.IsAny<CancellationToken>()), Times.Once);
        _canceller.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAnAccountThatNoLongerExists_WhenItsNotificationIsHandled_ThenItIsRecordedAndNothingChanges()
    {
        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(Guid.NewGuid())));

        // Assert
        Assert.True(output.Success);
        Assert.Single(_notifications.Query());
        Assert.Empty(_subscriptions.Query());
        _liveConnections.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenNoAccountInTheNotificationAndNoSubscriptionHeld_WhenHandled_ThenItIsRecordedAndNothingChanges()
    {
        // Arrange
        await AccountAsync();

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(null)));

        // Assert
        Assert.True(output.Success);
        Assert.Single(_notifications.Query());
        Assert.Empty(_subscriptions.Query());
    }

    [UnitFact]
    public async Task GivenASubscriptionHeldByAnotherAccount_WhenANotificationNamesThisOne_ThenNothingChanges()
    {
        // Arrange
        var holder = await AccountAsync();
        var other = await AccountAsync();
        await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(holder.PublicId)));

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(other.PublicId, "ntf_2",
            "subscription.past_due", "past_due", occurredAt: "2026-12-03T11:59:59Z")));

        // Assert
        Assert.True(output.Success);
        Assert.Equal(2, _notifications.Query().Count());
        var subscription = Assert.Single(_subscriptions.Query());
        Assert.Equal(holder.Id, subscription.AccountId);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
    }

    [UnitFact]
    public async Task GivenAnUnknownPrice_WhenASubscriptionIsCreated_ThenItIsRecordedAndNoSubscriptionIsMade()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(account.PublicId,
            price: "pri_not_configured")));

        // Assert
        Assert.True(output.Success);
        Assert.Single(_notifications.Query());
        Assert.Empty(_subscriptions.Query());
        _liveConnections.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenASubscriptionApplied_WhenTheSameNotificationArrivesAgain_ThenNothingChangesOrIsAnnounced()
    {
        // Arrange
        var account = await AccountAsync();
        var handler = CreateHandler();
        await handler.HandleAsync(CommandFor(SubscriptionNotification(account.PublicId)));
        _liveConnections.Invocations.Clear();
        var updatedAt = Assert.Single(_subscriptions.Query()).UpdatedAt;
        _clock.Advance(TimeSpan.FromMinutes(1));

        // Act
        var output = await handler.HandleAsync(CommandFor(SubscriptionNotification(account.PublicId)));

        // Assert
        Assert.Equal(PaddleNotificationMessages.AlreadyRecorded, Assert.Single(output.Messages));
        Assert.Equal(updatedAt, Assert.Single(_subscriptions.Query()).UpdatedAt);
        _liveConnections.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAnEventThatChangesNothingTheDevicesSee_WhenHandled_ThenItIsSavedWithoutAnnouncing()
    {
        // Arrange
        var account = await AccountAsync();
        await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(account.PublicId)));
        _liveConnections.Invocations.Clear();

        // Act
        await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(account.PublicId, "ntf_2",
            "subscription.activated", occurredAt: "2026-12-03T11:59:59Z")));

        // Assert
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 11, 59, 59, TimeSpan.Zero),
            Assert.Single(_subscriptions.Query()).LastEventAt);
        _liveConnections.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenTheFirstPaymentRefundedInFull_WhenHandled_ThenTheSubscriptionEndsAndPaddleIsToldToCancelIt()
    {
        // Arrange
        var account = await AccountAsync();
        await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(account.PublicId)));
        _liveConnections.Invocations.Clear();

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(RefundNotification()));

        // Assert
        Assert.True(output.Success);
        var subscription = Assert.Single(_subscriptions.Query());
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.True(subscription.PaddleCancelPending);
        Assert.Equal(s_now + SubscriptionSettings.Default.VaultRetention, account.VaultDeletesAt);
        _liveConnections.Verify(live => live.SubscriptionChangedAsync(account.PublicId,
            It.Is<SubscriptionView>(view => view.Status == "Ended" && !view.Active), It.IsAny<CancellationToken>()),
            Times.Once);
        _canceller.Verify(canceller => canceller.CancelAsync(account.PublicId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenPaddleCannotCancelNow_WhenARefundEndsTheSubscription_ThenTheEndStandsAndPaddleIsAnswered(
        bool throws)
    {
        // Arrange
        var account = await AccountAsync();
        await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(account.PublicId)));
        var cancel = _canceller.Setup(canceller => canceller.CancelAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()));

        if (throws)
        {
            cancel.ThrowsAsync(new HttpRequestException("unreachable"));
        }
        else
        {
            cancel.ReturnsAsync(false);
        }

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(RefundNotification()));

        // Assert
        Assert.True(output.Success);
        var subscription = Assert.Single(_subscriptions.Query());
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.True(subscription.PaddleCancelPending);
    }

    [UnitFact]
    public async Task GivenARefundAfterItsWindow_WhenHandled_ThenItIsRecordedAndTheSubscriptionGoesOn()
    {
        // Arrange
        var account = await AccountAsync();
        await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(account.PublicId)));

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(RefundNotification(createdAt: "2026-12-20T11:59:59Z")));

        // Assert
        Assert.True(output.Success);
        Assert.Equal(SubscriptionStatus.Active, Assert.Single(_subscriptions.Query()).Status);
        Assert.Equal(2, _notifications.Query().Count());
        _canceller.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAnOlderNotification_WhenHandled_ThenItIsRecordedAndDoesNotOverwriteTheNewerState()
    {
        // Arrange
        var account = await AccountAsync();
        await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(account.PublicId, "ntf_new",
            "subscription.past_due", "past_due", occurredAt: "2026-12-03T11:59:59Z")));

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(account.PublicId, "ntf_old",
            "subscription.updated", occurredAt: "2026-12-03T11:59:58Z")));

        // Assert
        Assert.True(output.Success);
        Assert.Equal(2, _notifications.Query().Count());
        Assert.Equal(SubscriptionStatus.PastDue, Assert.Single(_subscriptions.Query()).Status);
    }

    [UnitFact]
    public async Task GivenAnotherNotificationChangedTheSubscriptionMeanwhile_WhenSaved_ThenNothingIsRecordedAndPaddleRetries()
    {
        // Arrange
        var account = await AccountAsync();
        await CreateHandler().HandleAsync(CommandFor(SubscriptionNotification(account.PublicId)));
        var subscriptions = new FailingUpdates<Subscription>(_subscriptions, RelationalErrors.ConcurrencyMessage);

        // Act
        var output = await CreateHandler(subscriptions: subscriptions).HandleAsync(CommandFor(SubscriptionNotification(
            account.PublicId, "ntf_2", "subscription.past_due", "past_due", occurredAt: "2026-12-03T11:59:59Z")));

        // Assert
        Assert.False(output.Success);
        Assert.Equal(PaddleNotificationMessages.NotRecorded, Assert.Single(output.Errors));
        Assert.True(_unitOfWork.RolledBack);
        Assert.Equal(1, subscriptions.Updates);
    }

    [UnitFact]
    public async Task GivenAnEventTheServerOnlyRecords_WhenHandled_ThenItIsRecordedAndNothingIsLookedUp()
    {
        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(Notification(type: "customer.updated")));

        // Assert
        Assert.True(output.Success);
        Assert.Single(_notifications.Query());
        Assert.Empty(_subscriptions.Query());
    }

    private static IAsyncRepository<PaddleNotification, long> RepositoryWhoseInsertFailsWith(string error)
    {
        var empty = new AsyncFakeRepository<PaddleNotification, long>();
        var repository = new Mock<IAsyncRepository<PaddleNotification, long>>();
        repository.Setup(r => r.Query()).Returns(empty.Query);
        repository.Setup(r => r.CreateAsync(It.IsAny<PaddleNotification>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataOutput<long>.New.WithError(error));

        return repository.Object;
    }
}
