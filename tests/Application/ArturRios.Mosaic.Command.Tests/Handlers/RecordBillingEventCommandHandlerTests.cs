using ArturRios.Billing;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Logging;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class RecordBillingEventCommandHandlerTests
{
    private const string SubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b1";
    private const string OtherSubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b2";
    private const string CustomerId = "c4a1d2e3-0000-4000-8000-0000000000a1";
    private const string RawBody = """{"id":"evt_1","type":"subscription.created"}""";

    private static readonly DateTimeOffset s_now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_occurredAt = s_now.AddSeconds(-2);

    private readonly Mock<IBillingProvider> _provider = new();
    private readonly AsyncFakeRepository<BillingEvent, long> _events = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly RecordingUnitOfWork _unitOfWork = new();
    private readonly Mock<ILiveConnections> _liveConnections = new();
    private readonly FakeTimeProvider _clock = new(s_now);
    private readonly RecordingLoggerProvider _logs = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private RecordBillingEventCommandHandler CreateHandler(IAsyncRepository<BillingEvent, long>? events = null,
        IAsyncRepository<Subscription, long>? subscriptions = null) =>
        new(_provider.Object, events ?? _events, subscriptions ?? _subscriptions, _accounts, _unitOfWork,
            SubscriptionSettings.Default, _liveConnections.Object, _clock,
            new LoggerFactory([_logs]).CreateLogger<RecordBillingEventCommandHandler>());

    private static RecordBillingEventCommand Command() => new()
    {
        Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["webhook-id"] = "msg_1",
            ["webhook-timestamp"] = "1",
            ["webhook-signature"] = "v1,signature"
        },
        RawBody = RawBody
    };

    private void Reads(WebhookReading reading) =>
        _provider.Setup(provider => provider.ReadWebhook(It.IsAny<IReadOnlyDictionary<string, string>>(),
                It.IsAny<string>(), It.IsAny<DateTimeOffset>()))
            .Returns(reading);

    private void ReadsSubscription(Guid? accountId, string eventId = "evt_1",
        SubscriptionStates state = SubscriptionStates.Active, string? planCode = "syncplus",
        DateTimeOffset? occurredAt = null, string subscriptionId = SubscriptionId, string type = "subscription.created",
        bool cancelsAtPeriodEnd = false) =>
        Reads(new WebhookReading.Event(new BillingProviderEvent(eventId, type, occurredAt ?? s_occurredAt,
            new ProviderSubscription
            {
                Id = subscriptionId,
                CustomerId = CustomerId,
                State = state,
                RawStatus = state.ToString(),
                PlanCode = planCode,
                Cycle = planCode is null ? null : BillingCycles.Monthly,
                Quantity = 1,
                PeriodEndsAt = s_now.AddMonths(1),
                CancelsAtPeriodEnd = cancelsAtPeriodEnd,
                Reference = accountId?.ToString("D")
            }, null)));

    private async Task<Account> AccountAsync()
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-10));
        await _accounts.CreateAsync(account, Token);

        return account;
    }

    private async Task<Account> SubscribedAsync()
    {
        var account = await AccountAsync();
        ReadsSubscription(account.PublicId, "evt_created", occurredAt: s_now.AddMinutes(-10));
        await CreateHandler().HandleAsync(Command(), Token);
        _liveConnections.Invocations.Clear();

        return account;
    }

    [UnitFact]
    public async Task GivenAnEvent_WhenHandled_ThenTheProviderReadsTheHeadersAndBodyAsTheyArrived()
    {
        // Arrange
        IReadOnlyDictionary<string, string>? headers = null;
        string? body = null;
        _provider.Setup(provider => provider.ReadWebhook(It.IsAny<IReadOnlyDictionary<string, string>>(),
                It.IsAny<string>(), It.IsAny<DateTimeOffset>()))
            .Callback<IReadOnlyDictionary<string, string>, string, DateTimeOffset>((h, b, _) => (headers, body) = (h, b))
            .Returns(WebhookReading.Invalid.Instance);

        // Act
        await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.Equal("v1,signature", headers!["Webhook-Signature"]);
        Assert.Equal(RawBody, body);
        _provider.Verify(provider => provider.ReadWebhook(It.IsAny<IReadOnlyDictionary<string, string>>(), RawBody,
            s_now), Times.Once);
    }

    [UnitFact]
    public async Task GivenASignatureThatDoesNotVerify_WhenHandled_ThenItIsRefusedAndNothingIsRecorded()
    {
        // Arrange
        Reads(WebhookReading.Invalid.Instance);

        // Act
        var output = await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal(BillingEventMessages.SignatureRejected, Assert.Single(output.Errors));
        Assert.Empty(_events.Query());
    }

    [UnitFact]
    public async Task GivenASignedBodyThatCannotBeRead_WhenHandled_ThenItIsRefusedAsMalformed()
    {
        // Arrange
        Reads(WebhookReading.Unreadable.Instance);

        // Act
        var output = await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.Equal(BillingEventMessages.Malformed, Assert.Single(output.Errors));
        Assert.Empty(_events.Query());
    }

    [UnitFact]
    public async Task GivenAnEventOfNoSubscription_WhenHandled_ThenItIsIgnoredWithoutARecord()
    {
        // Arrange
        Reads(new WebhookReading.Event(new BillingProviderEvent("evt_1", "checkout.paid", s_occurredAt, null, null)));

        // Act
        var output = await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal(BillingEventMessages.Ignored, Assert.Single(output.Messages));
        Assert.Empty(_events.Query());
    }

    [UnitFact]
    public async Task GivenACheckoutsSubscriptionCreated_WhenHandled_ThenItIsRecordedAndTheAccountHasItAndItsDevicesAreTold()
    {
        // Arrange
        var account = await AccountAsync();
        ReadsSubscription(account.PublicId);

        // Act
        var output = await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal(BillingEventMessages.Recorded, Assert.Single(output.Messages));
        var recorded = Assert.Single(_events.Query());
        Assert.Equal("evt_1", recorded.EventId);
        Assert.Equal("subscription.created", recorded.EventType);
        Assert.Equal(s_occurredAt, recorded.OccurredAt);
        Assert.Equal(s_now, recorded.ProcessedAt);
        var subscription = Assert.Single(_subscriptions.Query());
        Assert.Equal(account.Id, subscription.AccountId);
        Assert.Equal(SubscriptionSource.Paid, subscription.Source);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Equal(BillingPeriod.Monthly, subscription.Period);
        Assert.Equal(SubscriptionId, subscription.ProviderSubscriptionId);
        Assert.Equal(CustomerId, subscription.ProviderCustomerId);
        Assert.Equal(1, _unitOfWork.Transactions);
        _liveConnections.Verify(live => live.SubscriptionChangedAsync(account.PublicId,
            It.Is<SubscriptionView>(view => view.Source == "Paid" && view.Plan == "SyncPlus" && view.Active),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenAnEventAlreadyRecorded_WhenHandledAgain_ThenItSucceedsWithoutASecondRecordOrAnnouncement()
    {
        // Arrange
        var account = await AccountAsync();
        ReadsSubscription(account.PublicId);
        var handler = CreateHandler();
        await handler.HandleAsync(Command(), Token);
        _liveConnections.Invocations.Clear();

        // Act
        var output = await handler.HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal(BillingEventMessages.AlreadyRecorded, Assert.Single(output.Messages));
        Assert.Single(_events.Query());
        _liveConnections.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenARaceTheOtherDeliveryWon_WhenTheInsertHitsTheUniqueIndex_ThenItSucceedsAsAlreadyRecorded()
    {
        // Arrange
        var account = await AccountAsync();
        ReadsSubscription(account.PublicId);

        // Act
        var output = await CreateHandler(RepositoryWhoseInsertFailsWith(RelationalErrors.UniqueViolationMessage))
            .HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal(BillingEventMessages.AlreadyRecorded, Assert.Single(output.Messages));
        _liveConnections.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenTheDatabaseFails_WhenTheEventIsRecorded_ThenItIsNotRecordedAndTheProviderSendsItAgain()
    {
        // Arrange
        var account = await AccountAsync();
        ReadsSubscription(account.PublicId);

        // Act
        var output = await CreateHandler(RepositoryWhoseInsertFailsWith("The database is unavailable."))
            .HandleAsync(Command(), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal(BillingEventMessages.NotRecorded, Assert.Single(output.Errors));
        Assert.True(_unitOfWork.RolledBack);
    }

    [UnitFact]
    public async Task GivenAnotherEventChangedTheSubscriptionMeanwhile_WhenSaved_ThenNothingIsRecordedAndTheProviderRetries()
    {
        // Arrange
        var account = await SubscribedAsync();
        var subscriptions = new FailingUpdates<Subscription>(_subscriptions, RelationalErrors.ConcurrencyMessage);
        ReadsSubscription(account.PublicId, "evt_2", SubscriptionStates.PastDue);

        // Act
        var output = await CreateHandler(subscriptions: subscriptions).HandleAsync(Command(), Token);

        // Assert
        Assert.Equal(BillingEventMessages.NotRecorded, Assert.Single(output.Errors));
        Assert.True(_unitOfWork.RolledBack);
        Assert.Equal(1, subscriptions.Updates);
    }

    [UnitFact]
    public async Task GivenAnotherAppsSubscription_WhenItsEventIsHandled_ThenItIsIgnoredWithoutARecordOrAnId()
    {
        // Arrange
        await AccountAsync();
        ReadsSubscription(null, subscriptionId: OtherSubscriptionId);

        // Act
        var output = await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal(BillingEventMessages.Ignored, Assert.Single(output.Messages));
        Assert.Empty(_events.Query());
        Assert.Empty(_subscriptions.Query());
        Assert.All(_logs.Entries, entry =>
        {
            Assert.True(entry.Level <= LogLevel.Debug, entry.ToString());
            Assert.DoesNotContain(OtherSubscriptionId, entry.ToString(), StringComparison.Ordinal);
        });
    }

    [UnitFact]
    public async Task GivenAnAccountThatNoLongerExists_WhenItsEventIsHandled_ThenItIsIgnoredWithoutARecord()
    {
        // Arrange
        ReadsSubscription(Guid.NewGuid());

        // Act
        var output = await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.Equal(BillingEventMessages.Ignored, Assert.Single(output.Messages));
        Assert.Empty(_events.Query());
        Assert.Empty(_subscriptions.Query());
    }

    [UnitFact]
    public async Task GivenAHeldSubscription_WhenAnEventWithoutAReferenceArrives_ThenItIsAppliedToItsHolder()
    {
        // Arrange
        var account = await SubscribedAsync();
        ReadsSubscription(null, "evt_2", SubscriptionStates.Unpaid);

        // Act
        var output = await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.Equal(BillingEventMessages.Recorded, Assert.Single(output.Messages));
        Assert.Equal(SubscriptionStatus.Unpaid, Assert.Single(_subscriptions.Query()).Status);
        _liveConnections.Verify(live => live.SubscriptionChangedAsync(account.PublicId,
            It.Is<SubscriptionView>(view => view.Status == "Unpaid" && !view.Active), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [UnitFact]
    public async Task GivenASubscriptionHeldByAnotherAccount_WhenAnEventNamesThisOne_ThenItIsRecordedAndNothingChanges()
    {
        // Arrange
        var holder = await SubscribedAsync();
        var other = await AccountAsync();
        ReadsSubscription(other.PublicId, "evt_2", SubscriptionStates.PastDue);

        // Act
        var output = await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal(2, _events.Query().Count());
        var subscription = Assert.Single(_subscriptions.Query());
        Assert.Equal(holder.Id, subscription.AccountId);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Warning
                                                && entry.ToString().Contains("account-mismatch", StringComparison.Ordinal));
    }

    [UnitFact]
    public async Task GivenASecondPaidSubscriptionForALiveOne_WhenHandled_ThenNothingChangesAndTheWarningNamesNoId()
    {
        // Arrange
        var account = await SubscribedAsync();
        ReadsSubscription(account.PublicId, "evt_2", subscriptionId: OtherSubscriptionId);

        // Act
        var output = await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal(SubscriptionId, Assert.Single(_subscriptions.Query()).ProviderSubscriptionId);
        var warnings = _logs.Entries.Where(entry => entry.Level == LogLevel.Warning).ToList();
        Assert.NotEmpty(warnings);
        Assert.All(warnings, warning =>
        {
            Assert.DoesNotContain(OtherSubscriptionId, warning.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(SubscriptionId, warning.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(account.PublicId.ToString(), warning.ToString(), StringComparison.Ordinal);
        });
    }

    [UnitFact]
    public async Task GivenAPlanTheServerDoesNotSell_WhenASubscriptionIsCreated_ThenItIsRecordedAndNoSubscriptionIsMade()
    {
        // Arrange
        var account = await AccountAsync();
        ReadsSubscription(account.PublicId, planCode: null);

        // Act
        var output = await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Single(_events.Query());
        Assert.Empty(_subscriptions.Query());
        _liveConnections.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenTheProviderCancelledTheSubscription_WhenHandled_ThenItEndsAtTheEventAndTheVaultIsDated()
    {
        // Arrange
        var account = await SubscribedAsync();
        ReadsSubscription(account.PublicId, "evt_2", SubscriptionStates.Canceled, type: "subscription.canceled");

        // Act
        var output = await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success);
        var subscription = Assert.Single(_subscriptions.Query());
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.Equal(s_occurredAt, subscription.CurrentPeriodEndsAt);
        Assert.Equal(s_occurredAt + SubscriptionSettings.Default.VaultRetention, account.VaultDeletesAt);
        _liveConnections.Verify(live => live.SubscriptionChangedAsync(account.PublicId,
            It.Is<SubscriptionView>(view => view.Status == "Ended" && !view.Active), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [UnitFact]
    public async Task GivenAnOlderEvent_WhenHandled_ThenItIsRecordedAndDoesNotOverwriteTheNewerState()
    {
        // Arrange
        var account = await SubscribedAsync();
        ReadsSubscription(account.PublicId, "evt_new", SubscriptionStates.PastDue, occurredAt: s_now.AddMinutes(-1));
        await CreateHandler().HandleAsync(Command(), Token);
        ReadsSubscription(account.PublicId, "evt_old", occurredAt: s_now.AddMinutes(-5), cancelsAtPeriodEnd: true);

        // Act
        var output = await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal(3, _events.Query().Count());
        Assert.Equal(SubscriptionStatus.PastDue, Assert.Single(_subscriptions.Query()).Status);
    }

    [UnitFact]
    public async Task GivenAnEventThatChangesNothingTheDevicesSee_WhenHandled_ThenItIsSavedWithoutAnnouncing()
    {
        // Arrange
        await SubscribedAsync();
        ReadsSubscription(null, "evt_2");

        // Act
        await CreateHandler().HandleAsync(Command(), Token);

        // Assert
        Assert.Equal(s_occurredAt, Assert.Single(_subscriptions.Query()).LastEventAt);
        _liveConnections.VerifyNoOtherCalls();
    }

    private static IAsyncRepository<BillingEvent, long> RepositoryWhoseInsertFailsWith(string error)
    {
        var empty = new AsyncFakeRepository<BillingEvent, long>();
        var repository = new Mock<IAsyncRepository<BillingEvent, long>>();
        repository.Setup(r => r.Query()).Returns(empty.Query);
        repository.Setup(r => r.CreateAsync(It.IsAny<BillingEvent>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataOutput<long>.New.WithError(error));

        return repository.Object;
    }
}
