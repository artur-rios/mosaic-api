using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Domain.Enums;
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
using static ArturRios.Mosaic.WebApi.Tests.Support.MonetaEvents;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-75 end to end: Moneta's events, signed with the test secret as Standard Webhooks signs them, posted to the real
///     endpoint, applied to the account's subscription in the database, announced on the live hub, and deciding whether
///     the account's uploads are accepted (FR-BL-02). Nothing reaches Moneta.
/// </summary>
public class BillingEventApplyTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly RecordingLoggerProvider _logs = new();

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
        });
    }

    private async Task<HttpResponseMessage> NotifyAsync(WebApiHost<Program> server, string type, object data,
        DateTimeOffset occurredAt, string? eventId = null)
    {
        var response = await PostAsync(server, Envelope(type, data, occurredAt, eventId), Now, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return response;
    }

    /// <summary>A checkout paid: the subscription it created, naming the account.</summary>
    private async Task<string> SubscribeAsync(WebApiHost<Program> server, Guid accountId, DateTimeOffset paidAt)
    {
        var subscriptionId = NewId("sub");
        await NotifyAsync(server, "subscription.created",
            Subscription(subscriptionId, accountId, periodEndsAt: paidAt.AddMonths(1)), paidAt.AddSeconds(2));

        return subscriptionId;
    }

    private static async Task<JsonElement> ReadSubscriptionAsync(WebApiHost<Program> server, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/subscription");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await server.Client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)).RootElement.GetProperty("data");
    }

    private static async Task<Answer> UploadOneAsync(WebApiHost<Program> server, SignedInDevice device, Guid key) =>
        await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [1, 2, 3], key);

    private static Task<int> RecordedAsync(WebApiHost<Program> server, params string[] eventIds) =>
        QueryDatabaseAsync(server, database => database.BillingEvents.CountAsync(x => eventIds.Contains(x.EventId), Token));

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
    public async Task GivenACheckoutPaid_WhenMonetaSendsItsSubscription_ThenItIsActiveTheDevicesAreToldAndUploadsAccepted()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await UploadOneAsync(server, device, key)).Status);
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

        // Act
        var subscriptionId = await SubscribeAsync(server, device.AccountId, Now.AddMinutes(-1));
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline && Count() == 0)
        {
            await Task.Delay(50, Token);
        }

        // Assert
        var announced = Assert.Single(Snapshot()).GetProperty("subscription");
        Assert.Equal("Paid", announced.GetProperty("source").GetString());
        Assert.Equal("SyncPlus", announced.GetProperty("plan").GetString());
        Assert.Equal("Monthly", announced.GetProperty("period").GetString());
        Assert.Equal("Active", announced.GetProperty("status").GetString());
        Assert.True(announced.GetProperty("active").GetBoolean());
        Assert.False(announced.TryGetProperty("paysWithPix", out _));
        Assert.Equal(JsonValueKind.Null, announced.GetProperty("scheduledChange").ValueKind);

        var read = await ReadSubscriptionAsync(server, device.Access.Token);
        Assert.True(read.GetProperty("paymentsEnabled").GetBoolean());
        Assert.Equal("Active", read.GetProperty("subscription").GetProperty("status").GetString());
        Assert.False(read.TryGetProperty("firstPaidAt", out _));
        Assert.Equal(10L * 1024 * 1024 * 1024, read.GetProperty("limits").GetProperty("quotaBytes").GetInt64());
        Assert.Equal(200L * 1024 * 1024, read.GetProperty("limits").GetProperty("itemBytes").GetInt64());
        Assert.DoesNotContain(subscriptionId, read.ToString());
        Assert.DoesNotContain(CustomerId, read.ToString());
        Assert.Equal(HttpStatusCode.OK, (await UploadOneAsync(server, device, key)).Status);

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
    public async Task GivenAnAccountThatDoesNotExist_WhenMonetaSendsItsSubscription_ThenItIsIgnoredAndNothingChanges()
    {
        // Arrange
        var server = Start();
        var eventId = NewId("evt");
        var accountId = Guid.NewGuid();

        // Act
        await NotifyAsync(server, "subscription.created", Subscription(NewId("sub"), accountId,
            periodEndsAt: Now.AddMonths(1)), Now.AddSeconds(-1), eventId);

        // Assert
        Assert.Equal(0, await RecordedAsync(server, eventId));
        Assert.Null(await SubscriptionOfAsync(server, accountId));
    }

    [FunctionalFact]
    public async Task GivenAnEventApplied_WhenMonetaSendsItAgain_ThenItIsAnsweredAndChangesNothing()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var subscriptionId = await SubscribeAsync(server, device.AccountId, Now.AddMinutes(-5));
        var pastDue = Envelope("subscription.updated", Subscription(subscriptionId, device.AccountId, "PastDue",
            periodEndsAt: Now.AddMonths(2)), Now.AddMinutes(-1));
        await PostAsync(server, pastDue, Now, Token);
        var before = await SubscriptionOfAsync(server, device.AccountId);
        _clock.Advance(TimeSpan.FromSeconds(2));

        // Act
        var again = await PostAsync(server, pastDue, Now, Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Contains(BillingEventMessages.AlreadyRecorded, await again.Content.ReadAsStringAsync(Token));
        var after = await SubscriptionOfAsync(server, device.AccountId);
        Assert.Equal(before!.UpdatedAt, after!.UpdatedAt);
        Assert.Equal(SubscriptionStatus.PastDue, after.Status);
    }

    [FunctionalFact]
    public async Task GivenEventsOutOfOrder_WhenTheOlderArrivesLast_ThenTheNewerStateStays()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var subscriptionId = await SubscribeAsync(server, device.AccountId, Now.AddMinutes(-10));
        await NotifyAsync(server, "subscription.updated", Subscription(subscriptionId, device.AccountId, "PastDue",
            periodEndsAt: Now.AddMonths(1)), Now.AddMinutes(-1));

        // Act
        await NotifyAsync(server, "subscription.updated", Subscription(subscriptionId, device.AccountId,
            priceId: SyncProYearly, periodEndsAt: Now.AddYears(1)), Now.AddMinutes(-2));

        // Assert
        var subscription = await SubscriptionOfAsync(server, device.AccountId);
        Assert.Equal(SubscriptionStatus.PastDue, subscription!.Status);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
    }

    [FunctionalFact]
    public async Task GivenARenewalThatFailed_WhenMonetaSaysItIsPastDue_ThenItShowsSoAndUploadsAreStillAccepted()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        var subscriptionId = await SubscribeAsync(server, device.AccountId, Now.AddDays(-31));

        // Act
        await NotifyAsync(server, "subscription.updated", Subscription(subscriptionId, device.AccountId, "PastDue",
            periodEndsAt: Now.AddDays(29)), Now.AddMinutes(-1));

        // Assert
        var read = await ReadSubscriptionAsync(server, device.Access.Token);
        Assert.Equal("PastDue", read.GetProperty("subscription").GetProperty("status").GetString());
        Assert.True(read.GetProperty("subscription").GetProperty("active").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await UploadOneAsync(server, device, key)).Status);
    }

    [FunctionalFact]
    public async Task GivenAPaymentOverdue_WhenMonetaSuspendsTheSubscription_ThenUploadsAreRefusedAsOverdueUntilItIsPaid()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        var subscriptionId = await SubscribeAsync(server, device.AccountId, Now.AddDays(-40));

        // Act
        await NotifyAsync(server, "subscription.updated", Subscription(subscriptionId, device.AccountId, "Suspended",
            periodEndsAt: Now.AddDays(-10)), Now.AddMinutes(-2));
        var suspended = await ReadSubscriptionAsync(server, device.Access.Token);
        var refused = await UploadOneAsync(server, device, key);
        await NotifyAsync(server, "subscription.updated", Subscription(subscriptionId, device.AccountId, "Active",
            periodEndsAt: Now.AddDays(20)), Now.AddMinutes(-1));

        // Assert
        Assert.Equal("Unpaid", suspended.GetProperty("subscription").GetProperty("status").GetString());
        Assert.False(suspended.GetProperty("subscription").GetProperty("active").GetBoolean());
        Assert.Equal(JsonValueKind.Null, suspended.GetProperty("vaultDeletesAt").ValueKind);
        Assert.Equal(HttpStatusCode.PaymentRequired, refused.Status);
        Assert.Contains(ItemMessages.PaymentOverdue, refused.Body.ToString());
        Assert.Equal(HttpStatusCode.OK, (await UploadOneAsync(server, device, key)).Status);
    }

    [FunctionalFact]
    public async Task GivenACancellationForThePeriodsEnd_WhenMonetaEndsItThen_ThenUploadsGoOnUntilThenAndStopAfter()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        // Minutes, not days: the device's access token has to outlive the period.
        var periodEnd = Now.AddMinutes(5);
        var subscriptionId = await SubscribeAsync(server, device.AccountId, periodEnd.AddMonths(-1));

        // Act
        await NotifyAsync(server, "subscription.updated", Subscription(subscriptionId, device.AccountId,
            periodEndsAt: periodEnd, cancelAtPeriodEnd: true), Now.AddMinutes(-1));
        var whileCancelled = await ReadSubscriptionAsync(server, device.Access.Token);
        var uploadWhileCancelled = await UploadOneAsync(server, device, key);
        _clock.Advance(TimeSpan.FromMinutes(5));
        var uploadPastThePeriod = await UploadOneAsync(server, device, key);
        await NotifyAsync(server, "subscription.canceled", Subscription(subscriptionId, device.AccountId, "Canceled",
            periodEndsAt: periodEnd), periodEnd);

        // Assert
        Assert.Equal("Cancelled", whileCancelled.GetProperty("subscription").GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, uploadWhileCancelled.Status);
        Assert.Equal(HttpStatusCode.OK, uploadPastThePeriod.Status);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await UploadOneAsync(server, device, key)).Status);
        var subscription = await SubscriptionOfAsync(server, device.AccountId);
        Assert.Equal(SubscriptionStatus.Ended, subscription!.Status);
        Assert.Equal(periodEnd.ToUnixTimeSeconds(), subscription.CurrentPeriodEndsAt!.Value.ToUnixTimeSeconds());
        var read = await ReadSubscriptionAsync(server, device.Access.Token);
        Assert.Equal(periodEnd.AddDays(30).ToUnixTimeSeconds(),
            read.GetProperty("vaultDeletesAt").GetDateTimeOffset().ToUnixTimeSeconds());
    }

    [FunctionalFact]
    public async Task GivenAPriceTheServerDoesNotKnow_WhenMonetaSendsIt_ThenItIsRecordedChangesNothingAndWarnsWithoutIds()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var subscriptionId = NewId("sub");
        var eventId = NewId("evt");

        // Act
        await NotifyAsync(server, "subscription.created", Subscription(subscriptionId, device.AccountId,
            priceId: "price_not_configured_here", periodEndsAt: Now.AddMonths(1)), Now.AddSeconds(-1), eventId);

        // Assert
        Assert.Equal(1, await RecordedAsync(server, eventId));
        Assert.Null(await SubscriptionOfAsync(server, device.AccountId));
        Assert.Contains(_logs.Entries, entry => entry.Message.Contains("unknown-price"));
        Assert.All(_logs.Entries, entry =>
        {
            Assert.DoesNotContain("price_not_configured_here", entry.ToString());
            Assert.DoesNotContain(subscriptionId, entry.ToString());
            Assert.DoesNotContain(device.AccountId.ToString(), entry.ToString());
        });
    }
}
