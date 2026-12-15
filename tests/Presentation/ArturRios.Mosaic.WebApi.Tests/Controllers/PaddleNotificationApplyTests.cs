using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Jobs;
using ArturRios.Mosaic.Infrastructure.Registration;
using ArturRios.Mosaic.Shared.Jobs;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.WebApi.Hubs;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using static ArturRios.Mosaic.WebApi.Tests.Support.ItemRequests;
using static ArturRios.Mosaic.WebApi.Tests.Support.PaddleNotifications;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-75 end to end: Paddle's notifications, signed with the test secret as Paddle signs them, posted to the real
///     endpoint, applied to the account's subscription in the database, announced on the live hub, and deciding whether
///     the account's uploads are accepted (FR-BL-02). Paddle's API is a stub: nothing reaches Paddle.
/// </summary>
public class PaddleNotificationApplyTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly RecordingLoggerProvider _logs = new();
    private readonly StubHandler _paddle = new(HttpStatusCode.OK, """{"data":{"status":"canceled"}}""");

    private DateTimeOffset Now => _clock.GetUtcNow();

    private WebApiHost<Program> Start()
    {
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        return StartServer(options =>
        {
            options.TimeProvider = _clock;
            options.LoggerProviders.Add(_logs);
            options.ConfigureServices = services =>
                services.AddHttpClient(InfrastructureServiceCollectionExtensions.PaddleClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => _paddle);
        });
    }

    private async Task<HttpResponseMessage> NotifyAsync(WebApiHost<Program> server, string eventType, object data,
        DateTimeOffset occurredAt, string? notificationId = null)
    {
        var response = await PostAsync(server, Envelope(eventType, data, occurredAt, notificationId), Now, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return response;
    }

    /// <summary>A checkout paid: Paddle's transaction, then the subscription it created, both naming the account.</summary>
    private async Task<(string SubscriptionId, string TransactionId)> SubscribeAsync(WebApiHost<Program> server,
        Guid accountId, DateTimeOffset paidAt, string method = "card")
    {
        var subscriptionId = NewId("sub");
        var transactionId = NewId("txn");
        await NotifyAsync(server, "transaction.completed",
            Transaction(transactionId, subscriptionId, accountId, paidAt, method), paidAt.AddSeconds(1));
        await NotifyAsync(server, "subscription.created",
            Subscription(subscriptionId, accountId, periodEndsAt: paidAt.AddMonths(1), firstBilledAt: paidAt,
                transactionId: transactionId), paidAt.AddSeconds(2));

        return (subscriptionId, transactionId);
    }

    private static async Task<JsonElement> ReadSubscriptionAsync(WebApiHost<Program> server, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/subscription");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await server.Client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)).RootElement.GetProperty("data");
    }

    private static async Task<HttpStatusCode> UploadOneAsync(WebApiHost<Program> server, SignedInDevice device, Guid key) =>
        (await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [1, 2, 3], key)).Status;

    /// <summary>How many of the notifications <paramref name="notificationIds" /> are recorded.</summary>
    private static Task<int> RecordedAsync(WebApiHost<Program> server, params string[] notificationIds) =>
        QueryDatabaseAsync(server, database =>
            database.PaddleNotifications.CountAsync(x => notificationIds.Contains(x.NotificationId), Token));

    private static Task<Domain.Entities.Subscription?> SubscriptionOfAsync(WebApiHost<Program> server, Guid accountId) =>
        QueryDatabaseAsync(server, database => database.Subscriptions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Account.PublicId == accountId, Token));

    private static HubConnection Connect(WebApiHost<Program> server, string token) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(server.Server.BaseAddress, SyncHub.Path), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();

    /// <summary>Waits until the hub has joined the device's connection to its account's groups.</summary>
    private static async Task ConnectedAsync(WebApiHost<Program> server, Guid accountId)
    {
        var connections = server.Services.GetRequiredService<SyncHubConnections>();
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline && connections.Of(accountId).Count < 1)
        {
            await Task.Delay(50, Token);
        }

        Assert.Single(connections.Of(accountId));
    }

    [FunctionalFact]
    public async Task GivenACheckoutPaid_WhenPaddleNotifiesIt_ThenTheSubscriptionIsActiveTheDevicesAreToldAndUploadsAccepted()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        Assert.Equal(HttpStatusCode.PaymentRequired, await UploadOneAsync(server, device, key));
        var told = new List<JsonElement>();
        await using var connection = Connect(server, device.Access.Token);
        connection.On<JsonElement>(SyncHubLiveConnections.SubscriptionChanged, payload =>
        {
            lock (told)
            {
                told.Add(payload);
            }
        });
        await connection.StartAsync(Token);
        await ConnectedAsync(server, device.AccountId);
        var paidAt = Now.AddMinutes(-1);

        // Act
        await SubscribeAsync(server, device.AccountId, paidAt, method: "pix");
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline && Count() == 0)
        {
            await Task.Delay(50, Token);
        }

        // Assert
        var announced = Assert.Single(Snapshot()).GetProperty("subscription");
        Assert.Equal("SyncPlus", announced.GetProperty("plan").GetString());
        Assert.Equal("Monthly", announced.GetProperty("period").GetString());
        Assert.Equal("Active", announced.GetProperty("status").GetString());
        Assert.True(announced.GetProperty("active").GetBoolean());
        Assert.True(announced.GetProperty("paysWithPix").GetBoolean());
        Assert.Equal(JsonValueKind.Null, announced.GetProperty("scheduledChange").ValueKind);

        var read = await ReadSubscriptionAsync(server, device.Access.Token);
        Assert.True(read.GetProperty("paymentsEnabled").GetBoolean());
        Assert.Equal("Active", read.GetProperty("subscription").GetProperty("status").GetString());
        Assert.Equal(paidAt.ToUnixTimeSeconds(), read.GetProperty("firstPaidAt").GetDateTimeOffset().ToUnixTimeSeconds());
        Assert.Equal(10L * 1024 * 1024 * 1024, read.GetProperty("limits").GetProperty("quotaBytes").GetInt64());
        Assert.Equal(200L * 1024 * 1024, read.GetProperty("limits").GetProperty("itemBytes").GetInt64());
        Assert.DoesNotContain("sub_", read.ToString());
        Assert.Equal(HttpStatusCode.OK, await UploadOneAsync(server, device, key));

        int Count()
        {
            lock (told)
            {
                return told.Count;
            }
        }

        List<JsonElement> Snapshot()
        {
            lock (told)
            {
                return [.. told];
            }
        }
    }

    [FunctionalFact]
    public async Task GivenAnAccountThatDoesNotExist_WhenPaddleNotifiesItsSubscription_ThenItIsRecordedAndNothingChanges()
    {
        // Arrange
        var server = Start();
        var notificationId = NewId("ntf");
        var accountId = Guid.NewGuid();

        // Act
        await NotifyAsync(server, "subscription.created", Subscription(NewId("sub"), accountId,
            periodEndsAt: Now.AddMonths(1)), Now.AddSeconds(-1), notificationId);

        // Assert
        Assert.Equal(1, await RecordedAsync(server, notificationId));
        Assert.Null(await SubscriptionOfAsync(server, accountId));
    }

    [FunctionalFact]
    public async Task GivenANotificationApplied_WhenPaddleSendsItAgain_ThenItIsAnsweredAndChangesNothing()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var (subscriptionId, _) = await SubscribeAsync(server, device.AccountId, Now.AddMinutes(-5));
        var notificationId = NewId("ntf");
        var pastDue = Envelope("subscription.past_due", Subscription(subscriptionId, device.AccountId, "past_due",
            periodEndsAt: Now.AddMonths(2)), Now.AddMinutes(-1), notificationId);
        await PostAsync(server, pastDue, Now, Token);
        var before = await SubscriptionOfAsync(server, device.AccountId);
        _clock.Advance(TimeSpan.FromSeconds(2));

        // Act
        var again = await PostAsync(server, pastDue, Now, Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Contains(PaddleNotificationMessages.AlreadyRecorded, await again.Content.ReadAsStringAsync(Token));
        var after = await SubscriptionOfAsync(server, device.AccountId);
        Assert.Equal(before!.UpdatedAt, after!.UpdatedAt);
        Assert.Equal(SubscriptionStatus.PastDue, after.Status);
    }

    [FunctionalFact]
    public async Task GivenNotificationsOutOfOrder_WhenTheOlderArrivesLast_ThenTheNewerStateStays()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var (subscriptionId, _) = await SubscribeAsync(server, device.AccountId, Now.AddMinutes(-10));
        await NotifyAsync(server, "subscription.updated", Subscription(subscriptionId, device.AccountId, "past_due",
            periodEndsAt: Now.AddMonths(1)), Now.AddMinutes(-1));

        // Act
        await NotifyAsync(server, "subscription.updated", Subscription(subscriptionId, device.AccountId,
            price: SyncProYearly, periodEndsAt: Now.AddYears(1)), Now.AddMinutes(-2));

        // Assert
        var subscription = await SubscriptionOfAsync(server, device.AccountId);
        Assert.Equal(SubscriptionStatus.PastDue, subscription!.Status);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
    }

    [FunctionalFact]
    public async Task GivenARenewalThatFailed_WhenPaddleSaysItIsPastDue_ThenItShowsSoAndUploadsAreStillAccepted()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        var (subscriptionId, _) = await SubscribeAsync(server, device.AccountId, Now.AddDays(-31));

        // Act
        await NotifyAsync(server, "subscription.past_due", Subscription(subscriptionId, device.AccountId, "past_due",
            periodEndsAt: Now.AddDays(29)), Now.AddMinutes(-1));

        // Assert
        var read = await ReadSubscriptionAsync(server, device.Access.Token);
        Assert.Equal("PastDue", read.GetProperty("subscription").GetProperty("status").GetString());
        Assert.True(read.GetProperty("subscription").GetProperty("active").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, await UploadOneAsync(server, device, key));
    }

    [FunctionalFact]
    public async Task GivenACancellationInThePortal_WhenPaddleCancelsAtThePeriodsEnd_ThenUploadsGoOnUntilThenAndStopAfter()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        // Minutes, not days: the device's access token has to outlive the period.
        var periodEnd = Now.AddMinutes(5);
        var (subscriptionId, _) = await SubscribeAsync(server, device.AccountId, periodEnd.AddMonths(-1));

        // Act
        await NotifyAsync(server, "subscription.updated", Subscription(subscriptionId, device.AccountId,
            periodEndsAt: periodEnd, scheduledAction: "cancel"), Now.AddMinutes(-1));
        var whileCancelled = await ReadSubscriptionAsync(server, device.Access.Token);
        var uploadWhileCancelled = await UploadOneAsync(server, device, key);
        _clock.Advance(TimeSpan.FromMinutes(5));
        await NotifyAsync(server, "subscription.canceled", Subscription(subscriptionId, device.AccountId, "canceled",
            canceledAt: periodEnd), periodEnd);

        // Assert
        Assert.Equal("Cancelled", whileCancelled.GetProperty("subscription").GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, uploadWhileCancelled);
        Assert.Equal(HttpStatusCode.PaymentRequired, await UploadOneAsync(server, device, key));
        var subscription = await SubscriptionOfAsync(server, device.AccountId);
        Assert.Equal(SubscriptionStatus.Cancelled, subscription!.Status);
        Assert.Equal(periodEnd.ToUnixTimeSeconds(), subscription.CurrentPeriodEndsAt!.Value.ToUnixTimeSeconds());
    }

    [FunctionalFact]
    public async Task GivenTheFirstPaymentRefundedWithinItsWindow_WhenPaddleNotifiesIt_ThenItEndsAndPaddleStopsBillingIt()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        var (subscriptionId, transactionId) = await SubscribeAsync(server, device.AccountId, Now.AddDays(-3));

        // Act
        await NotifyAsync(server, "adjustment.created", Refund(transactionId, subscriptionId, Now.AddMinutes(-2)),
            Now.AddMinutes(-1));

        // Assert
        var read = await ReadSubscriptionAsync(server, device.Access.Token);
        Assert.Equal("Ended", read.GetProperty("subscription").GetProperty("status").GetString());
        Assert.False(read.GetProperty("subscription").GetProperty("active").GetBoolean());
        Assert.Equal(Now.AddDays(30).ToUnixTimeSeconds(),
            read.GetProperty("vaultDeletesAt").GetDateTimeOffset().ToUnixTimeSeconds());
        Assert.Equal(HttpStatusCode.PaymentRequired, await UploadOneAsync(server, device, key));
        Assert.Equal([$"POST /subscriptions/{subscriptionId}/cancel"], _paddle.Calls);
        Assert.False((await SubscriptionOfAsync(server, device.AccountId))!.PaddleCancelPending);
    }

    [FunctionalFact]
    public async Task GivenARefundAfterTheWindow_WhenPaddleNotifiesIt_ThenTheSubscriptionGoesOn()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var (subscriptionId, transactionId) = await SubscribeAsync(server, device.AccountId, Now.AddDays(-20));

        // Act
        await NotifyAsync(server, "adjustment.updated", Refund(transactionId, subscriptionId, Now.AddDays(-1)),
            Now.AddMinutes(-1));

        // Assert
        Assert.Equal(SubscriptionStatus.Active, (await SubscriptionOfAsync(server, device.AccountId))!.Status);
        Assert.Empty(_paddle.Calls);
    }

    [FunctionalFact]
    public async Task GivenPaddleDownWhenARefundEndsTheSubscription_WhenTheDailyJobRunsLater_ThenPaddleIsAskedAgain()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var (subscriptionId, transactionId) = await SubscribeAsync(server, device.AccountId, Now.AddDays(-1));
        _paddle.Status = HttpStatusCode.ServiceUnavailable;
        await NotifyAsync(server, "adjustment.created", Refund(transactionId, subscriptionId, Now.AddMinutes(-2)),
            Now.AddMinutes(-1));
        var pending = (await SubscriptionOfAsync(server, device.AccountId))!;
        _paddle.Status = HttpStatusCode.OK;

        // Act
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var job = scope.ServiceProvider.GetServices<IDailyJob>().OfType<SubscriptionEndJob>().Single();
            await job.RunAsync(Token);
        }

        // Assert
        Assert.Equal(SubscriptionStatus.Ended, pending.Status);
        Assert.True(pending.PaddleCancelPending);
        Assert.False((await SubscriptionOfAsync(server, device.AccountId))!.PaddleCancelPending);
        Assert.Equal(2, _paddle.Calls.Count(call => call == $"POST /subscriptions/{subscriptionId}/cancel"));
    }

    [FunctionalFact]
    public async Task GivenAPriceTheServerDoesNotKnow_WhenPaddleNotifiesIt_ThenItIsRecordedChangesNothingAndWarnsWithoutIds()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var subscriptionId = NewId("sub");
        var notificationId = NewId("ntf");

        // Act
        await NotifyAsync(server, "subscription.created", Subscription(subscriptionId, device.AccountId,
            price: "pri_not_configured_here", periodEndsAt: Now.AddMonths(1)), Now.AddSeconds(-1), notificationId);

        // Assert
        Assert.Equal(1, await RecordedAsync(server, notificationId));
        Assert.Null(await SubscriptionOfAsync(server, device.AccountId));
        Assert.Contains(_logs.Entries, entry => entry.Message.Contains("unknown-price"));
        Assert.All(_logs.Entries.Where(entry => entry.Message.Contains("Paddle")), entry =>
        {
            Assert.DoesNotContain("pri_not_configured_here", entry.ToString());
            Assert.DoesNotContain(subscriptionId, entry.ToString());
            Assert.DoesNotContain(device.AccountId.ToString(), entry.ToString());
        });
    }

    [FunctionalFact]
    public async Task GivenASubscriptionWithoutItsCreationYet_WhenOnlyThePaymentArrived_ThenTheAccountSyncsAlready()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);

        // Act
        await NotifyAsync(server, "transaction.completed",
            Transaction(NewId("txn"), NewId("sub"), device.AccountId, Now.AddMinutes(-1)), Now.AddSeconds(-30));

        // Assert
        Assert.Equal(HttpStatusCode.OK, await UploadOneAsync(server, device, key));
    }
}
