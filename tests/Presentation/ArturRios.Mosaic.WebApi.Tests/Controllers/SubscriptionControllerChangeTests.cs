using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Registration;
using ArturRios.Mosaic.Shared.Jobs;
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
///     UC-73 end to end: previewing, changing and keeping the plan through the real endpoints, Paddle's API a stub and its
///     notifications signed as Paddle signs them; the daily jobs run on the server's own clock, moved to the renewal, so
///     the scheduled change is seen reaching Paddle and applying at the renewal only (AF-03 included).
/// </summary>
public class SubscriptionControllerChangeTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string ChangeRoute = "/api/subscription/change";
    private const string PreviewRoute = "/api/subscription/change/preview";
    private const string SyncPlusYearly = "pri_functional_syncplus_yearly";
    private const string SyncProMonthly = "pri_functional_syncpro_monthly";
    private const string SyncProYearlyPrice = SyncProYearly;
    private const long MegaByte = 1024L * 1024;
    private const long GigaByte = 1024L * MegaByte;

    private const string ImmediatePreview = """
        {"data":{"currency_code":"USD","next_billed_at":"2027-01-12T09:30:00Z",
        "update_summary":{"result":{"action":"charge","amount":"467","currency_code":"USD"}},
        "recurring_transaction_details":{"totals":{"grand_total":"1500","currency_code":"USD"}}}}
        """;

    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly RecordingLoggerProvider _logs = new();
    private readonly StubHandler _paddle = new(HttpStatusCode.OK, """{"data":{"updated_at":"2026-12-15T10:00:00Z"}}""");

    private readonly Guid _identity = Guid.NewGuid();

    private DateTimeOffset Now => _clock.GetUtcNow();

    /// <summary>
    ///     Moves the server's clock to <paramref name="at" />, and signs a device of the same account in again there: an
    ///     access token lasts minutes, and the clock moves by days.
    /// </summary>
    private async Task<SignedInDevice> MoveToAsync(WebApiHost<Program> server, DateTimeOffset at)
    {
        _clock.SetUtcNow(at);

        return await SignInDeviceAsync(server, _identity);
    }

    private WebApiHost<Program> Start(bool payments = true)
    {
        if (payments)
        {
            foreach (var (name, value) in FunctionalFixture.PaymentsOn())
            {
                Env.Set(name, value);
            }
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

    private async Task NotifyAsync(WebApiHost<Program> server, string eventType, object data, DateTimeOffset occurredAt)
    {
        var response = await PostAsync(server, Envelope(eventType, data, occurredAt), Now, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>A checkout paid a second ago: its period ends a month from then.</summary>
    private async Task<(string SubscriptionId, DateTimeOffset PeriodEnd)> SubscribeAsync(WebApiHost<Program> server,
        Guid accountId, string method = "card", string price = SyncPlusMonthly, int months = 1)
    {
        var paidAt = Now.AddSeconds(-10);
        var periodEnd = paidAt.AddMonths(months);
        var subscriptionId = NewId("sub");
        var transactionId = NewId("txn");
        await NotifyAsync(server, "transaction.completed",
            Transaction(transactionId, subscriptionId, accountId, paidAt, method, price: price), paidAt.AddSeconds(1));
        await NotifyAsync(server, "subscription.created",
            Subscription(subscriptionId, accountId, price: price, periodEndsAt: periodEnd, firstBilledAt: paidAt,
                transactionId: transactionId), paidAt.AddSeconds(2));

        return (subscriptionId, periodEnd);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Data)> SendAsync(WebApiHost<Program> server,
        string? token, HttpMethod method, string route, object? body = null)
    {
        using var request = new HttpRequestMessage(method, route);

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        var response = await server.Client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        var data = text.Length > 0 && JsonDocument.Parse(text).RootElement.TryGetProperty("data", out var found)
            ? found.Clone()
            : default;

        return (response.StatusCode, data);
    }

    private static Task<(HttpStatusCode Status, JsonElement Data)> ChangeAsync(WebApiHost<Program> server, string token,
        string plan, string period) =>
        SendAsync(server, token, HttpMethod.Post, ChangeRoute, new { plan, period });

    private static Task<(HttpStatusCode Status, JsonElement Data)> PreviewAsync(WebApiHost<Program> server,
        string token, string plan, string period) =>
        SendAsync(server, token, HttpMethod.Post, PreviewRoute, new { plan, period });

    private static Task<(HttpStatusCode Status, JsonElement Data)> KeepAsync(WebApiHost<Program> server, string token) =>
        SendAsync(server, token, HttpMethod.Delete, ChangeRoute);

    private static async Task<JsonElement> ReadSubscriptionAsync(WebApiHost<Program> server, string token)
    {
        var (status, data) = await SendAsync(server, token, HttpMethod.Get, "/api/subscription");
        Assert.Equal(HttpStatusCode.OK, status);

        return data;
    }

    private static Task<Domain.Entities.Subscription?> SubscriptionOfAsync(WebApiHost<Program> server, Guid accountId) =>
        QueryDatabaseAsync(server, database => database.Subscriptions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Account.PublicId == accountId, Token));

    private static Task<int> StoreAsync(WebApiHost<Program> server, Guid accountId, long bytes) =>
        QueryDatabaseAsync(server, database => database.Accounts.Where(x => x.PublicId == accountId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.StoredBytes, bytes), Token));

    private static async Task RunJobAsync(WebApiHost<Program> server, string name)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetServices<IDailyJob>().Single(job => job.Name == name).RunAsync(Token);
    }

    /// <summary>
    ///     The PATCHes sent for <paramref name="subscriptionId" />: the daily jobs run over the whole database, which the
    ///     functional tests share.
    /// </summary>
    private string[] Patches(string subscriptionId) =>
    [
        .. _paddle.Sent.Select(sent => sent.Call)
            .Where(call => call.StartsWith($"PATCH /subscriptions/{subscriptionId}", StringComparison.Ordinal))
    ];

    /// <summary>The body of the last PATCH sent for <paramref name="subscriptionId" />.</summary>
    private string? LastPatch(string subscriptionId, string path = "") =>
        _paddle.Sent.LastOrDefault(sent => sent.Call == $"PATCH /subscriptions/{subscriptionId}{path}").Body;

    private static string Refusal(JsonElement data) => data.GetProperty("refusal").GetProperty("code").GetString()!;

    [FunctionalFact]
    public async Task GivenACardPaidPlan_WhenAnUpgradeIsPreviewedAndConfirmed_ThenPaddleChargesTheDifferenceAndItsNotificationAppliesIt()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId);
        _paddle.Body = ImmediatePreview;

        // Act
        var (previewed, preview) = await PreviewAsync(server, device.Access.Token, "SyncPro", "Monthly");
        _paddle.Body = """{"data":{"updated_at":"2026-12-15T10:00:00Z"}}""";
        var (changed, change) = await ChangeAsync(server, device.Access.Token, "SyncPro", "Monthly");

        // Assert
        Assert.Equal(HttpStatusCode.OK, previewed);
        Assert.Equal("Now", preview.GetProperty("when").GetString());
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("effectiveAt").ValueKind);
        Assert.Equal(467, preview.GetProperty("chargeNow").GetProperty("amountMinor").GetInt64());
        Assert.Equal("USD", preview.GetProperty("chargeNow").GetProperty("currency").GetString());
        Assert.Equal(1500, preview.GetProperty("renewal").GetProperty("amountMinor").GetInt64());
        Assert.Equal(HttpStatusCode.OK, changed);
        Assert.Equal("Now", change.GetProperty("when").GetString());
        Assert.Equal([$"PATCH /subscriptions/{subscriptionId}/preview", $"PATCH /subscriptions/{subscriptionId}"],
            Patches(subscriptionId));
        Assert.Equal(
            $$$"""{"items":[{"price_id":"{{{SyncProMonthly}}}","quantity":1}],"proration_billing_mode":"prorated_immediately","on_payment_failure":"prevent_change"}""",
            LastPatch(subscriptionId));

        // The server does not set the plan itself: Paddle's notification does (step 2, BR-67).
        Assert.Equal("SyncPlus", (await ReadSubscriptionAsync(server, device.Access.Token))
            .GetProperty("subscription").GetProperty("plan").GetString());
        await NotifyAsync(server, "subscription.updated",
            Subscription(subscriptionId, device.AccountId, price: SyncProMonthly, periodEndsAt: periodEnd), Now);
        var read = await ReadSubscriptionAsync(server, device.Access.Token);
        Assert.Equal("SyncPro", read.GetProperty("subscription").GetProperty("plan").GetString());
        Assert.Equal(100 * GigaByte, read.GetProperty("limits").GetProperty("quotaBytes").GetInt64());
    }

    [FunctionalFact]
    public async Task GivenAMonthlyPlan_WhenItMovesToYearly_ThenItAppliesAtOnceWithTheDifferenceCharged()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, _) = await SubscribeAsync(server, device.AccountId);

        // Act
        var (status, change) = await ChangeAsync(server, device.Access.Token, "SyncPlus", "Yearly");

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Now", change.GetProperty("when").GetString());
        Assert.Contains($"\"price_id\":\"{SyncPlusYearly}\"", LastPatch(subscriptionId), StringComparison.Ordinal);
        Assert.Contains("prorated_immediately", LastPatch(subscriptionId), StringComparison.Ordinal);
    }

    [FunctionalFact]
    public async Task GivenAPixPaidPlan_WhenItIsUpgraded_ThenTheUpgradeWaitsForTheRenewalAndPaddleIsNotAskedNow()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId, method: "pix");
        _paddle.Body = """
            {"data":{"currency_code":"BRL","next_billed_at":"2027-01-12T09:30:00Z",
            "update_summary":{"result":{"action":"charge","amount":"0","currency_code":"BRL"}},
            "recurring_transaction_details":{"totals":{"grand_total":"7490"}}}}
            """;

        // Act
        var (previewed, preview) = await PreviewAsync(server, device.Access.Token, "SyncPro", "Monthly");
        var (changed, change) = await ChangeAsync(server, device.Access.Token, "SyncPro", "Monthly");

        // Assert
        Assert.Equal(HttpStatusCode.OK, previewed);
        Assert.Equal("Renewal", preview.GetProperty("when").GetString());
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("chargeNow").ValueKind);
        Assert.Equal(7490, preview.GetProperty("renewal").GetProperty("amountMinor").GetInt64());
        Assert.Equal("BRL", preview.GetProperty("renewal").GetProperty("currency").GetString());
        Assert.Contains("do_not_bill", LastPatch(subscriptionId, "/preview"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, changed);
        Assert.Equal("Renewal", change.GetProperty("when").GetString());
        Assert.Equal(periodEnd, change.GetProperty("effectiveAt").GetDateTimeOffset(), TimeSpan.FromMilliseconds(1));
        Assert.Single(Patches(subscriptionId));
        var scheduled = change.GetProperty("subscription").GetProperty("scheduledChange");
        Assert.Equal("SyncPro", scheduled.GetProperty("plan").GetString());
        Assert.Equal("Monthly", scheduled.GetProperty("period").GetString());
    }

    [FunctionalFact]
    public async Task GivenADowngradeThatFits_WhenItIsScheduled_ThenPaddleIsToldNearTheRenewalAndTheSmallerPlanAppliesThenOnly()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId);
        await StoreAsync(server, device.AccountId, 500 * MegaByte);

        // Act: scheduled, and nothing reaches Paddle a month before the renewal.
        var (status, change) = await ChangeAsync(server, device.Access.Token, "Sync", "Monthly");
        await RunJobAsync(server, "scheduled-change");

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Renewal", change.GetProperty("when").GetString());
        Assert.Empty(Patches(subscriptionId));
        Assert.Null((await SubscriptionOfAsync(server, device.AccountId))!.ScheduledSentAt);

        // Two days before the renewal, the daily job tells Paddle to bill the smaller plan from it.
        device = await MoveToAsync(server, periodEnd.AddDays(-2));
        await RunJobAsync(server, "scheduled-change");
        Assert.Equal([$"PATCH /subscriptions/{subscriptionId}"], Patches(subscriptionId));
        Assert.Equal(
            $$$"""{"items":[{"price_id":"{{{SyncMonthly}}}","quantity":1}],"proration_billing_mode":"do_not_bill"}""",
            LastPatch(subscriptionId));
        Assert.NotNull((await SubscriptionOfAsync(server, device.AccountId))!.ScheduledSentAt);
        await RunJobAsync(server, "scheduled-change");
        Assert.Single(Patches(subscriptionId));

        // Paddle's notification of the new price, before the renewal, keeps the plan paid for.
        await NotifyAsync(server, "subscription.updated",
            Subscription(subscriptionId, device.AccountId, price: SyncMonthly, periodEndsAt: periodEnd), Now);
        var held = (await ReadSubscriptionAsync(server, device.Access.Token)).GetProperty("subscription");
        Assert.Equal("SyncPlus", held.GetProperty("plan").GetString());
        Assert.Equal("Sync", held.GetProperty("scheduledChange").GetProperty("plan").GetString());

        // The renewal applies it.
        device = await MoveToAsync(server, periodEnd.AddMinutes(5));
        await NotifyAsync(server, "subscription.updated",
            Subscription(subscriptionId, device.AccountId, price: SyncMonthly, periodEndsAt: periodEnd.AddMonths(1)),
            periodEnd.AddMinutes(1));
        var renewed = await ReadSubscriptionAsync(server, device.Access.Token);
        Assert.Equal("Sync", renewed.GetProperty("subscription").GetProperty("plan").GetString());
        Assert.Equal(JsonValueKind.Null, renewed.GetProperty("subscription").GetProperty("scheduledChange").ValueKind);
        Assert.Equal(GigaByte, renewed.GetProperty("limits").GetProperty("quotaBytes").GetInt64());
    }

    [FunctionalFact]
    public async Task GivenAYearlyPlan_WhenItMovesToMonthly_ThenItWaitsForTheRenewalWhichPaddleKeeps()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId, price: SyncProYearlyPrice,
            months: 12);

        // Act
        var (status, change) = await ChangeAsync(server, device.Access.Token, "SyncPro", "Monthly");
        device = await MoveToAsync(server, periodEnd.AddDays(-1));
        await RunJobAsync(server, "scheduled-change");

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Renewal", change.GetProperty("when").GetString());
        Assert.Equal([$"PATCH /subscriptions/{subscriptionId}"], Patches(subscriptionId));
        Assert.Contains($"\"price_id\":\"{SyncProMonthly}\"", LastPatch(subscriptionId), StringComparison.Ordinal);
        Assert.Contains("\"proration_billing_mode\":\"do_not_bill\",\"next_billed_at\":\"", LastPatch(subscriptionId),
            StringComparison.Ordinal);
    }

    [FunctionalFact]
    public async Task GivenARenewalWithinThreeDays_WhenADowngradeIsScheduled_ThenPaddleIsToldAtOnce()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId);
        device = await MoveToAsync(server, periodEnd.AddDays(-1));

        // Act
        var (status, _) = await ChangeAsync(server, device.Access.Token, "Sync", "Monthly");

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal([$"PATCH /subscriptions/{subscriptionId}"], Patches(subscriptionId));
        Assert.NotNull((await SubscriptionOfAsync(server, device.AccountId))!.ScheduledSentAt);
    }

    [FunctionalFact]
    public async Task GivenPaddleRenewingNow_WhenADowngradeIsScheduledThatClose_ThenItIsNotScheduled()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (_, periodEnd) = await SubscribeAsync(server, device.AccountId);
        device = await MoveToAsync(server, periodEnd.AddMinutes(-10));
        _paddle.Status = HttpStatusCode.Conflict;
        _paddle.Body = """{"error":{"type":"request_error","code":"subscription_locked_renewal"}}""";

        // Act
        var (status, data) = await ChangeAsync(server, device.Access.Token, "Sync", "Monthly");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("renewal-in-progress", Refusal(data));
        Assert.Null((await SubscriptionOfAsync(server, device.AccountId))!.ScheduledPlan);
    }

    [FunctionalFact]
    public async Task GivenADowngradeTheDataDoesNotFit_WhenItIsPreviewedOrChanged_ThenItIsRefusedSayingHowMuchToDelete()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        await SubscribeAsync(server, device.AccountId);
        await StoreAsync(server, device.AccountId, GigaByte + 5 * MegaByte);

        // Act
        var (previewed, preview) = await PreviewAsync(server, device.Access.Token, "Sync", "Monthly");
        var (changed, change) = await ChangeAsync(server, device.Access.Token, "Sync", "Yearly");

        // Assert
        foreach (var (status, data) in new[] { (previewed, preview), (changed, change) })
        {
            Assert.Equal(HttpStatusCode.Conflict, status);
            var refusal = data.GetProperty("refusal");
            Assert.Equal("data-too-large", refusal.GetProperty("code").GetString());
            Assert.Equal(GigaByte + 5 * MegaByte, refusal.GetProperty("storedBytes").GetInt64());
            Assert.Equal(GigaByte, refusal.GetProperty("quotaBytes").GetInt64());
            Assert.Equal(5 * MegaByte, refusal.GetProperty("excessBytes").GetInt64());
        }

        Assert.Equal(0, _paddle.Requests);
        Assert.Null((await SubscriptionOfAsync(server, device.AccountId))!.ScheduledPlan);
    }

    [FunctionalFact]
    public async Task GivenAScheduledDowngradeTheDataOutgrew_WhenTheWarningDaysArriveAndTheRenewalPasses_ThenDevicesAreWarnedAndUploadsRefused()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var key = await ContentKeyAsync(server, device.DeviceId);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId);
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(server, device.Access.Token, "Sync", "Monthly")).Status);
        await StoreAsync(server, device.AccountId, GigaByte + 3 * MegaByte);

        // Act: eight days before the renewal is outside the seven warning days; six is within them.
        device = await MoveToAsync(server, periodEnd.AddDays(-8));
        await RunJobAsync(server, "downgrade-warning");
        var early = (await ReadSubscriptionAsync(server, device.Access.Token)).GetProperty("subscription");
        var listener = await MoveToAsync(server, periodEnd.AddDays(-6));
        var told = new List<JsonElement>();
        await using var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.Server.BaseAddress, SyncHub.Path), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(listener.Access.Token);
            })
            .Build();
        connection.On<JsonElement>(SyncHubLiveConnections.SubscriptionChanged, payload =>
        {
            lock (told)
            {
                told.Add(payload);
            }
        });
        await connection.StartAsync(Token);
        await ConnectedAsync(server, listener.AccountId);
        await RunJobAsync(server, "downgrade-warning");

        // Assert
        Assert.Equal(JsonValueKind.Null, early.GetProperty("scheduledChange").GetProperty("excessBytes").ValueKind);
        var warning = await WaitForAsync(told, 1);
        await connection.StopAsync(Token);
        Assert.Equal(3 * MegaByte, warning.GetProperty("subscription").GetProperty("scheduledChange")
            .GetProperty("excessBytes").GetInt64());
        Assert.Equal(3 * MegaByte, (await ReadSubscriptionAsync(server, listener.Access.Token)).GetProperty("subscription")
            .GetProperty("scheduledChange").GetProperty("excessBytes").GetInt64());

        // At the renewal the smaller plan applies anyway, and uploads are refused until the data fits.
        device = await MoveToAsync(server, periodEnd.AddDays(-2));
        await RunJobAsync(server, "scheduled-change");
        await NotifyAsync(server, "subscription.updated",
            Subscription(subscriptionId, device.AccountId, price: SyncMonthly, periodEndsAt: periodEnd), Now);
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [1, 2, 3], key)).Status);
        device = await MoveToAsync(server, periodEnd.AddMinutes(5));
        await NotifyAsync(server, "subscription.updated",
            Subscription(subscriptionId, device.AccountId, price: SyncMonthly, periodEndsAt: periodEnd.AddMonths(1)),
            periodEnd.AddMinutes(1));
        var renewed = await ReadSubscriptionAsync(server, device.Access.Token);
        Assert.Equal("Sync", renewed.GetProperty("subscription").GetProperty("plan").GetString());
        Assert.True(renewed.GetProperty("limits").GetProperty("storedBytes").GetInt64()
                    > renewed.GetProperty("limits").GetProperty("quotaBytes").GetInt64());
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [1, 2, 3], key)).Status);
    }

    private static async Task<JsonElement> WaitForAsync(List<JsonElement> told, int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline)
        {
            lock (told)
            {
                if (told.Count >= count)
                {
                    return told[count - 1];
                }
            }

            await Task.Delay(50, Token);
        }

        throw new TimeoutException("SubscriptionChanged was not announced.");
    }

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
    public async Task GivenADowngradePaddleWasNotToldOf_WhenThePlanIsKept_ThenTheScheduleIsClearedWithoutAskingPaddle()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, _) = await SubscribeAsync(server, device.AccountId);
        await ChangeAsync(server, device.Access.Token, "Sync", "Monthly");

        // Act
        var (status, data) = await KeepAsync(server, device.Access.Token);
        var (again, _) = await KeepAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(JsonValueKind.Null, data.GetProperty("subscription").GetProperty("scheduledChange").ValueKind);
        Assert.Equal(HttpStatusCode.OK, again);
        Assert.Empty(Patches(subscriptionId));
        Assert.Null((await SubscriptionOfAsync(server, device.AccountId))!.ScheduledPlan);
    }

    [FunctionalFact]
    public async Task GivenADowngradePaddleWasToldOf_WhenThePlanIsKept_ThenPaddleBillsTheCurrentPlanAgainAndItsLateNotificationIsSkipped()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId);
        await ChangeAsync(server, device.Access.Token, "Sync", "Monthly");
        device = await MoveToAsync(server, periodEnd.AddDays(-2));
        await RunJobAsync(server, "scheduled-change");
        var toldAt = Now;
        device = await MoveToAsync(server, toldAt.AddMinutes(1));
        var undoneAt = Now;
        _paddle.Body = $$$"""{"data":{"updated_at":"{{{undoneAt.UtcDateTime:yyyy-MM-ddTHH:mm:ss.ffffffZ}}}"}}""";

        // Act
        var (status, _) = await KeepAsync(server, device.Access.Token);
        await NotifyAsync(server, "subscription.updated",
            Subscription(subscriptionId, device.AccountId, price: SyncMonthly, periodEndsAt: periodEnd), toldAt);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(2, Patches(subscriptionId).Length);
        Assert.Equal(
            $$$"""{"items":[{"price_id":"{{{SyncPlusMonthly}}}","quantity":1}],"proration_billing_mode":"do_not_bill"}""",
            LastPatch(subscriptionId));
        var subscription = (await SubscriptionOfAsync(server, device.AccountId))!;
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Null(subscription.ScheduledPlan);
        Assert.Null(subscription.ScheduledSentAt);
    }

    [FunctionalFact]
    public async Task GivenPaddleUnreachable_WhenAToldDowngradeIsKept_ThenTheChangeStaysScheduled()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (_, periodEnd) = await SubscribeAsync(server, device.AccountId);
        await ChangeAsync(server, device.Access.Token, "Sync", "Monthly");
        device = await MoveToAsync(server, periodEnd.AddDays(-2));
        await RunJobAsync(server, "scheduled-change");
        _paddle.Status = HttpStatusCode.InternalServerError;

        // Act
        var (status, data) = await KeepAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("paddle-unavailable", Refusal(data));
        Assert.Equal(Plan.Sync, (await SubscriptionOfAsync(server, device.AccountId))!.ScheduledPlan);
    }

    [FunctionalFact]
    public async Task GivenAScheduledChange_WhenPaddleRenewsAtTheOldPrice_ThenTheChangeMovesToTheNextRenewalWithAWarning()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId);
        await ChangeAsync(server, device.Access.Token, "Sync", "Monthly");
        device = await MoveToAsync(server, periodEnd.AddMinutes(5));

        // Act
        await NotifyAsync(server, "subscription.updated",
            Subscription(subscriptionId, device.AccountId, periodEndsAt: periodEnd.AddMonths(1)), periodEnd.AddMinutes(1));

        // Assert
        var subscription = (await SubscriptionOfAsync(server, device.AccountId))!;
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Equal(Plan.Sync, subscription.ScheduledPlan);
        Assert.Equal(periodEnd.AddMonths(1), subscription.ScheduledAt!.Value, TimeSpan.FromMilliseconds(1));
        Assert.Contains(_logs.Entries, entry =>
            entry.Message == "The scheduled change missed the renewal and moves to the next one");
    }

    [FunctionalTheory]
    [InlineData("Gold", "Monthly", HttpStatusCode.BadRequest, "plan-invalid")]
    [InlineData("SyncPro", "Weekly", HttpStatusCode.BadRequest, "plan-invalid")]
    [InlineData("SyncPlus", "Monthly", HttpStatusCode.Conflict, "plan-current")]
    public async Task GivenAPlanThatIsNoChange_WhenItIsAskedFor_ThenItIsRefused(string plan, string period,
        HttpStatusCode expected, string code)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, _) = await SubscribeAsync(server, device.AccountId);

        // Act
        var (status, data) = await ChangeAsync(server, device.Access.Token, plan, period);

        // Assert
        Assert.Equal(expected, status);
        Assert.Equal(code, Refusal(data));
        Assert.Empty(Patches(subscriptionId));
    }

    [FunctionalFact]
    public async Task GivenAnAccountWithoutAPlan_WhenItChangesOrPreviews_ThenThereIsNoPaidSubscriptionToChange()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);

        // Act
        var (changed, change) = await ChangeAsync(server, device.Access.Token, "SyncPro", "Monthly");
        var (previewed, preview) = await PreviewAsync(server, device.Access.Token, "SyncPro", "Monthly");
        var (kept, keep) = await KeepAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, changed);
        Assert.Equal("no-paid-subscription", Refusal(change));
        Assert.Equal(HttpStatusCode.Conflict, previewed);
        Assert.Equal("no-paid-subscription", Refusal(preview));
        Assert.Equal(HttpStatusCode.OK, kept);
        Assert.Equal(JsonValueKind.Null, keep.GetProperty("subscription").ValueKind);
        Assert.Equal(0, _paddle.Requests);
    }

    [FunctionalTheory]
    [InlineData("past_due", null, "subscription-past-due")]
    [InlineData("active", "cancel", "subscription-cancelled")]
    public async Task GivenASubscriptionPaddleWillNotChange_WhenItsPlanIsChanged_ThenItIsRefusedWithoutAskingPaddle(
        string status, string? scheduledAction, string code)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId);
        await NotifyAsync(server, "subscription.updated", Subscription(subscriptionId, device.AccountId, status,
            periodEndsAt: periodEnd, scheduledAction: scheduledAction), Now);

        // Act
        var (answered, data) = await ChangeAsync(server, device.Access.Token, "SyncPro", "Monthly");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, answered);
        Assert.Equal(code, Refusal(data));
        Assert.Equal(0, _paddle.Requests);
    }

    [FunctionalFact]
    public async Task GivenAScheduledChange_WhenAnotherIsAskedFor_ThenTheUserIsToldToKeepThePlanFirst()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        await SubscribeAsync(server, device.AccountId);
        await ChangeAsync(server, device.Access.Token, "Sync", "Monthly");

        // Act
        var (status, data) = await ChangeAsync(server, device.Access.Token, "SyncPro", "Monthly");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("change-scheduled", Refusal(data));
    }

    [FunctionalTheory]
    [InlineData(HttpStatusCode.BadRequest, "subscription_payment_declined", HttpStatusCode.PaymentRequired, "payment-declined")]
    [InlineData(HttpStatusCode.Conflict, "subscription_locked_renewal", HttpStatusCode.Conflict, "renewal-in-progress")]
    [InlineData(HttpStatusCode.InternalServerError, "internal_error", HttpStatusCode.ServiceUnavailable, "paddle-unavailable")]
    public async Task GivenPaddleRefusingAnUpgrade_WhenItIsConfirmed_ThenNothingChangesAndTheAppIsToldWhy(
        HttpStatusCode paddleStatus, string paddleCode, HttpStatusCode expected, string code)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        await SubscribeAsync(server, device.AccountId);
        _paddle.Status = paddleStatus;
        _paddle.Body = $$$"""{"error":{"type":"request_error","code":"{{{paddleCode}}}"}}""";

        // Act
        var (status, data) = await ChangeAsync(server, device.Access.Token, "SyncPro", "Monthly");
        var (previewed, _) = await PreviewAsync(server, device.Access.Token, "SyncPro", "Monthly");

        // Assert
        Assert.Equal(expected, status);
        Assert.Equal(code, Refusal(data));
        Assert.Equal(expected, previewed);
        Assert.Equal("SyncPlus", (await ReadSubscriptionAsync(server, device.Access.Token))
            .GetProperty("subscription").GetProperty("plan").GetString());
    }

    [FunctionalFact]
    public async Task GivenAnAccountPastItsBudget_WhenItChangesThePlanAgain_ThenItIsToldToWait()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_PLAN_CHANGE_PERMIT_LIMIT", "1");
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, _) = await SubscribeAsync(server, device.AccountId);
        _paddle.Body = ImmediatePreview;
        await PreviewAsync(server, device.Access.Token, "SyncPro", "Monthly");

        // Act
        using var request = new HttpRequestMessage(HttpMethod.Post, ChangeRoute)
        {
            Content = JsonContent.Create(new { plan = "SyncPro", period = "Monthly" })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", device.Access.Token);
        var response = await server.Client.SendAsync(request, Token);

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Single(Patches(subscriptionId));
    }

    [FunctionalFact]
    public async Task GivenPaymentsOff_WhenThePlanIsChangedPreviewedOrKept_ThenTheEndpointsAreNotFound()
    {
        // Arrange
        var server = Start(payments: false);
        var token = await IssueTokenAsync(server);

        // Act
        var (changed, _) = await ChangeAsync(server, token, "Sync", "Monthly");
        var (previewed, _) = await PreviewAsync(server, token, "Sync", "Monthly");
        var (kept, _) = await KeepAsync(server, token);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, changed);
        Assert.Equal(HttpStatusCode.NotFound, previewed);
        Assert.Equal(HttpStatusCode.NotFound, kept);
        Assert.Equal(0, _paddle.Requests);
    }

    [FunctionalFact]
    public async Task GivenNoAccessToken_WhenThePlanIsChangedPreviewedOrKept_ThenItIsUnauthorized()
    {
        // Arrange
        var server = Start();

        // Act
        var (changed, _) = await SendAsync(server, null, HttpMethod.Post, ChangeRoute, new { plan = "Sync", period = "Monthly" });
        var (previewed, _) = await SendAsync(server, null, HttpMethod.Post, PreviewRoute, new { plan = "Sync", period = "Monthly" });
        var (kept, _) = await SendAsync(server, null, HttpMethod.Delete, ChangeRoute);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, changed);
        Assert.Equal(HttpStatusCode.Unauthorized, previewed);
        Assert.Equal(HttpStatusCode.Unauthorized, kept);
    }

    [FunctionalFact]
    public async Task GivenABodyOverItsLimit_WhenThePlanIsChangedOrPreviewed_ThenItIsTooLarge()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var padding = new string('x', 8 * 1024);

        // Act
        var (changed, _) = await SendAsync(server, device.Access.Token, HttpMethod.Post, ChangeRoute,
            new { plan = "Sync", period = "Monthly", padding });
        var (previewed, _) = await SendAsync(server, device.Access.Token, HttpMethod.Post, PreviewRoute,
            new { plan = "Sync", period = "Monthly", padding });

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, changed);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, previewed);
    }
}
