using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Billing.Moneta.Registration;
using ArturRios.Mosaic.Command.Sessions;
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
using static ArturRios.Mosaic.WebApi.Tests.Support.MonetaEvents;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-73 end to end: previewing, changing and keeping the plan through the real endpoints, Moneta's API a fake and its
///     events signed as Standard Webhooks signs them. Moneta decides when a change applies: the server asks it at once,
///     and its event of the subscription sets the plan, at once or at the renewal.
/// </summary>
public class SubscriptionControllerChangeTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string ChangeRoute = "/api/subscription/change";
    private const string PreviewRoute = "/api/subscription/change/preview";
    private const long MegaByte = 1024L * 1024;
    private const long GigaByte = 1024L * MegaByte;

    private static readonly string s_syncPlusYearly = FakeMoneta.PriceId("syncplus", "yearly");
    private static readonly string s_syncProMonthly = FakeMoneta.PriceId("syncpro", "monthly");

    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly RecordingLoggerProvider _logs = new();
    private readonly FakeMoneta _moneta = new();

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
                services.AddHttpClient(MonetaBillingRegistration.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => _moneta);
        });
    }

    private async Task NotifyAsync(WebApiHost<Program> server, object data, DateTimeOffset occurredAt)
    {
        var response = await PostAsync(server, Envelope("subscription.updated", data, occurredAt), Now, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>A checkout paid ten seconds ago: its period ends a month (or a year) from then.</summary>
    private async Task<(string SubscriptionId, DateTimeOffset PeriodEnd)> SubscribeAsync(WebApiHost<Program> server,
        Guid accountId, string? priceId = null, int months = 1)
    {
        var paidAt = Now.AddSeconds(-10);
        var periodEnd = paidAt.AddMonths(months);
        var subscriptionId = NewId("sub");
        var response = await PostAsync(server, Envelope("subscription.created",
            Subscription(subscriptionId, accountId, priceId: priceId, periodEndsAt: periodEnd), paidAt.AddSeconds(2)),
            Now, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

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

    /// <summary>The price each change of <paramref name="subscriptionId" /> asked Moneta for, in order.</summary>
    private string?[] ChangesSent(string subscriptionId) =>
    [
        .. _moneta.Sent.Where(sent => sent.Call == $"POST /subscriptions/{subscriptionId}/change")
            .Select(sent => JsonDocument.Parse(sent.Body!).RootElement.GetProperty("priceId").GetString())
    ];

    private static string Refusal(JsonElement data) => data.GetProperty("refusal").GetProperty("code").GetString()!;

    [FunctionalFact]
    public async Task GivenAPaidPlan_WhenAnUpgradeIsPreviewedAndConfirmed_ThenMonetaIsAskedAndItsEventAppliesIt()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId);

        // Act
        var (previewed, preview) = await PreviewAsync(server, device.Access.Token, "SyncPro", "Monthly");
        var (changed, change) = await ChangeAsync(server, device.Access.Token, "SyncPro", "Monthly");

        // Assert
        Assert.Equal(HttpStatusCode.OK, previewed);
        Assert.Equal("Now", preview.GetProperty("when").GetString());
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("effectiveAt").ValueKind);
        Assert.False(preview.TryGetProperty("chargeNow", out _));
        var price = preview.GetProperty("price");
        Assert.Equal("Monthly", price.GetProperty("period").GetString());
        Assert.Equal([7490L, 1500L],
            price.GetProperty("amounts").EnumerateArray().Select(amount => amount.GetProperty("amount").GetInt64()));
        Assert.Equal(HttpStatusCode.OK, changed);
        Assert.Equal("Now", change.GetProperty("when").GetString());
        Assert.Equal([s_syncProMonthly], ChangesSent(subscriptionId));

        // The server does not set the plan itself: Moneta's event does (step 2, BR-67).
        Assert.Equal("SyncPlus", (await ReadSubscriptionAsync(server, device.Access.Token))
            .GetProperty("subscription").GetProperty("plan").GetString());
        await NotifyAsync(server, Subscription(subscriptionId, device.AccountId, priceId: s_syncProMonthly,
            periodEndsAt: periodEnd), Now);
        var read = await ReadSubscriptionAsync(server, device.Access.Token);
        Assert.Equal("SyncPro", read.GetProperty("subscription").GetProperty("plan").GetString());
        Assert.Equal(100 * GigaByte, read.GetProperty("limits").GetProperty("quotaBytes").GetInt64());
    }

    [FunctionalFact]
    public async Task GivenAMonthlyPlan_WhenItMovesToYearly_ThenItAppliesAtOnce()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, _) = await SubscribeAsync(server, device.AccountId);

        // Act
        var (status, data) = await ChangeAsync(server, device.Access.Token, "SyncPlus", "Yearly");

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Now", data.GetProperty("when").GetString());
        Assert.Equal([s_syncPlusYearly], ChangesSent(subscriptionId));
        Assert.Null((await SubscriptionOfAsync(server, device.AccountId))!.ScheduledPlan);
    }

    [FunctionalFact]
    public async Task GivenADowngradeThatFits_WhenItIsChanged_ThenMonetaIsAskedAtOnceAndTheSmallerPlanAppliesAtTheRenewalOnly()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId);

        // Act
        var (status, data) = await ChangeAsync(server, device.Access.Token, "Sync", "Monthly");

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Renewal", data.GetProperty("when").GetString());
        Assert.Equal(periodEnd.ToUnixTimeSeconds(), data.GetProperty("effectiveAt").GetDateTimeOffset().ToUnixTimeSeconds());
        Assert.Equal([SyncMonthly], ChangesSent(subscriptionId));
        var scheduled = (await ReadSubscriptionAsync(server, device.Access.Token)).GetProperty("subscription");
        Assert.Equal("SyncPlus", scheduled.GetProperty("plan").GetString());
        Assert.Equal("Sync", scheduled.GetProperty("scheduledChange").GetProperty("plan").GetString());

        // Moneta's event of the renewal applies it, and the schedule is done.
        device = await MoveToAsync(server, periodEnd.AddMinutes(5));
        await NotifyAsync(server, Subscription(subscriptionId, device.AccountId, priceId: SyncMonthly,
            periodEndsAt: periodEnd.AddMonths(1)), periodEnd.AddMinutes(1));
        var renewed = (await ReadSubscriptionAsync(server, device.Access.Token)).GetProperty("subscription");
        Assert.Equal("Sync", renewed.GetProperty("plan").GetString());
        Assert.Equal(JsonValueKind.Null, renewed.GetProperty("scheduledChange").ValueKind);
    }

    [FunctionalFact]
    public async Task GivenAYearlyPlan_WhenItMovesToMonthly_ThenItWaitsForTheRenewal()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId, s_syncPlusYearly, months: 12);

        // Act
        var (status, data) = await ChangeAsync(server, device.Access.Token, "SyncPro", "Monthly");

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Renewal", data.GetProperty("when").GetString());
        Assert.Equal([s_syncProMonthly], ChangesSent(subscriptionId));
        var subscription = await SubscriptionOfAsync(server, device.AccountId);
        Assert.Equal(Domain.Enums.Plan.SyncPro, subscription!.ScheduledPlan);
        Assert.Equal(periodEnd.ToUnixTimeSeconds(), subscription.ScheduledAt!.Value.ToUnixTimeSeconds());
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

        Assert.Empty(_moneta.Calls);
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

        // Until the renewal the plan paid for holds; at it, the smaller plan applies anyway, and uploads are refused
        // until the data fits.
        device = await MoveToAsync(server, periodEnd.AddDays(-2));
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [1, 2, 3], key)).Status);
        device = await MoveToAsync(server, periodEnd.AddMinutes(5));
        await NotifyAsync(server, Subscription(subscriptionId, device.AccountId, priceId: SyncMonthly,
            periodEndsAt: periodEnd.AddMonths(1)), periodEnd.AddMinutes(1));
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
    public async Task GivenAScheduledDowngrade_WhenThePlanIsKept_ThenMonetaIsAskedForTheCurrentPlanAndTheScheduleIsCleared()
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
        Assert.Equal([SyncMonthly, SyncPlusMonthly], ChangesSent(subscriptionId));
        Assert.Null((await SubscriptionOfAsync(server, device.AccountId))!.ScheduledPlan);
    }

    [FunctionalFact]
    public async Task GivenMonetaUnreachable_WhenAScheduledDowngradeIsKept_ThenTheChangeStaysScheduled()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        await SubscribeAsync(server, device.AccountId);
        await ChangeAsync(server, device.Access.Token, "Sync", "Monthly");
        _moneta.Unavailable(FakeMoneta.Change);

        // Act
        var (status, data) = await KeepAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("billing-unavailable", Refusal(data));
        Assert.Equal(Domain.Enums.Plan.Sync, (await SubscriptionOfAsync(server, device.AccountId))!.ScheduledPlan);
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
        await SubscribeAsync(server, device.AccountId);

        // Act
        var (status, data) = await ChangeAsync(server, device.Access.Token, plan, period);

        // Assert
        Assert.Equal(expected, status);
        Assert.Equal(code, Refusal(data));
        Assert.Empty(_moneta.Calls);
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
        Assert.Empty(_moneta.Calls);
    }

    [FunctionalTheory]
    [InlineData("PastDue", false, "subscription-past-due")]
    [InlineData("Suspended", false, "subscription-unpaid")]
    [InlineData("Active", true, "subscription-cancelled")]
    public async Task GivenASubscriptionThatCannotChange_WhenItsPlanIsChanged_ThenItIsRefusedWithoutAskingMoneta(
        string state, bool cancelAtPeriodEnd, string code)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, periodEnd) = await SubscribeAsync(server, device.AccountId);
        await NotifyAsync(server, Subscription(subscriptionId, device.AccountId, state, periodEndsAt: periodEnd,
            cancelAtPeriodEnd: cancelAtPeriodEnd), Now);

        // Act
        var (answered, data) = await ChangeAsync(server, device.Access.Token, "SyncPro", "Monthly");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, answered);
        Assert.Equal(code, Refusal(data));
        Assert.Empty(_moneta.Calls);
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
    [InlineData(false, HttpStatusCode.Conflict, "change-refused")]
    [InlineData(true, HttpStatusCode.ServiceUnavailable, "billing-unavailable")]
    public async Task GivenMonetaNotTakingAnUpgrade_WhenItIsConfirmed_ThenNothingChangesAndTheAppIsToldWhy(
        bool unreachable, HttpStatusCode expected, string code)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        await SubscribeAsync(server, device.AccountId);

        if (unreachable)
        {
            _moneta.Unavailable(FakeMoneta.Change);
        }
        else
        {
            _moneta.Refuse(FakeMoneta.Change, "subscription-not-active");
        }

        // Act
        var (status, data) = await ChangeAsync(server, device.Access.Token, "SyncPro", "Monthly");
        var (previewed, _) = await PreviewAsync(server, device.Access.Token, "SyncPro", "Monthly");

        // Assert
        Assert.Equal(expected, status);
        Assert.Equal(code, Refusal(data));
        Assert.Equal(HttpStatusCode.OK, previewed);
        Assert.Equal("SyncPlus", (await ReadSubscriptionAsync(server, device.Access.Token))
            .GetProperty("subscription").GetProperty("plan").GetString());
        Assert.Null((await SubscriptionOfAsync(server, device.AccountId))!.ScheduledPlan);
    }

    [FunctionalFact]
    public async Task GivenAnAccountPastItsBudget_WhenItChangesThePlanAgain_ThenItIsToldToWaitAndPreviewsStillAnswer()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_PLAN_CHANGE_PERMIT_LIMIT", "1");
        var server = Start();
        var device = await SignInDeviceAsync(server, _identity);
        var (subscriptionId, _) = await SubscribeAsync(server, device.AccountId);
        await PreviewAsync(server, device.Access.Token, "SyncPro", "Monthly");
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(server, device.Access.Token, "SyncPro", "Monthly")).Status);

        // Act
        using var request = new HttpRequestMessage(HttpMethod.Post, ChangeRoute)
        {
            Content = JsonContent.Create(new { plan = "SyncPro", period = "Yearly" })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", device.Access.Token);
        var response = await server.Client.SendAsync(request, Token);
        var (previewed, _) = await PreviewAsync(server, device.Access.Token, "SyncPro", "Yearly");

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Single(ChangesSent(subscriptionId));
        Assert.Equal(HttpStatusCode.OK, previewed);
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
        Assert.Empty(_moneta.Calls);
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
