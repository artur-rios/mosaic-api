using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Billing.Moneta.Registration;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Jobs;
using ArturRios.Mosaic.Shared.Jobs;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using static ArturRios.Mosaic.WebApi.Tests.Support.ItemRequests;
using static ArturRios.Mosaic.WebApi.Tests.Support.MonetaEvents;

namespace ArturRios.Mosaic.WebApi.Tests.Jobs;

/// <summary>
///     UC-76 end to end on the server: a grant past its end is shown ended, refuses uploads and is marked ended by the
///     daily job, all three at the same instant and with the same deletion date; a paid subscription ends when Moneta
///     says so, the job reading back a cancelled, past-due or unpaid one whose event never arrived; 30 days later the
///     deletion job deletes the vault and keeps the account, and a device that holds the vault uploads it again once
///     subscribed. The jobs run as the scheduler runs them, on a clock the test holds still; Moneta is a fake.
/// </summary>
public class SubscriptionEndTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string Password = "correct horse battery staple";

    private static readonly TimeSpan s_retention = TimeSpan.FromDays(30);

    private readonly FakeTimeProvider _clock =
        new(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));

    private readonly RecordingLoggerProvider _logs = new();
    private readonly FakeMoneta _moneta = new();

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
                services.AddHttpClient(MonetaBillingRegistration.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => _moneta);
        });
    }

    /// <summary>
    ///     The calls Moneta was sent about <paramref name="subscriptionId" />: the daily jobs run over the whole database,
    ///     which the functional tests share.
    /// </summary>
    private string[] CallsFor(string subscriptionId) =>
        [.. _moneta.Calls.Where(call => call.Contains(subscriptionId, StringComparison.Ordinal))];

    private static async Task RunAsync(WebApiHost<Program> server, string job)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetServices<IDailyJob>().Single(x => x.Name == job).RunAsync(Token);
    }

    /// <summary>
    ///     Gives the account a subscription as Moneta's events or a grant leave it: Moneta's identifier of it, for a paid
    ///     one.
    /// </summary>
    private Task<string?> SubscriptionAsync(WebApiHost<Program> server, Guid accountId, SubscriptionStatus status,
        DateTimeOffset? periodEndsAt, SubscriptionSource source = SubscriptionSource.Paid) =>
        QueryDatabaseAsync(server, async database =>
        {
            var account = await database.Accounts.SingleAsync(x => x.PublicId == accountId, Token);
            var subscription = await database.Subscriptions.SingleOrDefaultAsync(x => x.AccountId == account.Id, Token);

            if (subscription is null)
            {
                subscription = new Subscription { AccountId = account.Id };
                database.Subscriptions.Add(subscription);
            }

            subscription.Source = source;
            subscription.Plan = Plan.Sync;
            subscription.Period = source == SubscriptionSource.Paid ? BillingPeriod.Monthly : null;
            subscription.Status = status;
            subscription.ProviderSubscriptionId = source == SubscriptionSource.Paid ? NewId("sub") : null;
            subscription.CurrentPeriodEndsAt = periodEndsAt;
            subscription.UpdatedAt = Now.AddDays(-10);
            await database.SaveChangesAsync(Token);

            return subscription.ProviderSubscriptionId;
        });

    private static Task<(Subscription? Subscription, Account Account)> StoredAsync(WebApiHost<Program> server,
        Guid accountId) =>
        QueryDatabaseAsync(server, async database => (
            await database.Subscriptions.AsNoTracking().SingleOrDefaultAsync(x => x.Account.PublicId == accountId, Token),
            await database.Accounts.AsNoTracking().SingleAsync(x => x.PublicId == accountId, Token)));

    private static async Task<JsonElement> ReadSubscriptionAsync(WebApiHost<Program> server, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/subscription");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await server.Client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)).RootElement.GetProperty("data");
    }

    private static string? StatusOf(JsonElement read) =>
        read.GetProperty("subscription").GetProperty("status").GetString();

    private static DateTimeOffset? DeletesAt(JsonElement read) =>
        read.GetProperty("vaultDeletesAt").ValueKind == JsonValueKind.Null
            ? null
            : read.GetProperty("vaultDeletesAt").GetDateTimeOffset();

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(WebApiHost<Program> server,
        HttpMethod method, string route, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await server.Client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);

        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private static string RandomBytes(int length)
    {
        var bytes = new byte[length];
        Random.Shared.NextBytes(bytes);

        return Convert.ToBase64String(bytes);
    }

    private static Dictionary<string, object?> Envelope() => new()
    {
        ["wrappedKey"] = RandomBytes(73),
        ["salt"] = RandomBytes(16),
        ["opsLimit"] = 3,
        ["memLimit"] = 268435456L
    };

    private static Dictionary<string, object?> NewVault(Guid personalKey, int? vaultKeyVersion = null) => new()
    {
        ["passphraseEnvelope"] = Envelope(),
        ["recoveryEnvelope"] = Envelope(),
        ["contentKeys"] = new[]
        {
            new Dictionary<string, object?>
            {
                ["id"] = personalKey.ToString(), ["kind"] = "Personal", ["wrappedKey"] = RandomBytes(73)
            }
        },
        ["vaultKeyVersion"] = vaultKeyVersion
    };

    /// <summary>A vault made through <c>POST /api/vault</c>, with two items uploaded under its personal key.</summary>
    private async Task<(Guid Key, Guid[] Items)> VaultWithItemsAsync(WebApiHost<Program> server, SignedInDevice device)
    {
        var key = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Created,
            (await SendAsync(server, HttpMethod.Post, "/api/vault", device.Access.Token, NewVault(key))).Status);
        Guid[] items = [Guid.NewGuid(), Guid.NewGuid()];

        foreach (var item in items)
        {
            Assert.Equal(HttpStatusCode.OK, (await UploadAsync(server, device.Access.Token, item, [1, 2, 3], key)).Status);
        }

        return (key, items);
    }

    private string[] StoredFiles(Guid accountId)
    {
        var directory = Path.Combine(Fixture.StorageRoot, "items", accountId.ToString("N"));

        return Directory.Exists(directory) ? Directory.GetFiles(directory) : [];
    }

    private static Task<(int Items, int Keys, int Envelopes, int Devices)> VaultRowsAsync(WebApiHost<Program> server,
        Guid accountId) =>
        QueryDatabaseAsync(server, async database => (
            await database.Items.CountAsync(x => x.Account.PublicId == accountId, Token),
            await database.ContentKeys.CountAsync(x => x.Account.PublicId == accountId, Token),
            await database.VaultEnvelopes.CountAsync(x => x.Account.PublicId == accountId, Token),
            await database.Devices.CountAsync(x => x.Account.PublicId == accountId, Token)));

    [FunctionalFact]
    public async Task GivenAGrantUntilADate_WhenTheDatePasses_ThenTheViewTheUploadsAndTheJobAgreeAtThatInstant()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        var grantEnd = Now.AddSeconds(1);
        await SubscriptionAsync(server, device.AccountId, SubscriptionStatus.Active, grantEnd, SubscriptionSource.Grant);

        // Act: one second before the end, then at it.
        var before = await ReadSubscriptionAsync(server, device.Access.Token);
        var uploadBefore = (await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [1], key)).Status;
        await RunAsync(server, "subscription-end");
        var (storedBefore, _) = await StoredAsync(server, device.AccountId);
        _clock.Advance(TimeSpan.FromSeconds(1));
        var shown = await ReadSubscriptionAsync(server, device.Access.Token);
        var uploadAtEnd = (await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [2], key)).Status;
        await RunAsync(server, "subscription-end");
        var afterJob = await ReadSubscriptionAsync(server, device.Access.Token);
        var (stored, account) = await StoredAsync(server, device.AccountId);

        // Assert
        Assert.Equal("Active", StatusOf(before));
        Assert.Null(DeletesAt(before));
        Assert.Equal(HttpStatusCode.OK, uploadBefore);
        Assert.Equal(SubscriptionStatus.Active, storedBefore!.Status);

        Assert.Equal("Ended", StatusOf(shown));
        Assert.False(shown.GetProperty("subscription").GetProperty("active").GetBoolean());
        Assert.Equal(grantEnd + s_retention, DeletesAt(shown));
        Assert.Equal(HttpStatusCode.PaymentRequired, uploadAtEnd);

        Assert.Equal(SubscriptionStatus.Ended, stored!.Status);
        Assert.Equal(grantEnd + s_retention, account.VaultDeletesAt);
        Assert.Equal("Ended", StatusOf(afterJob));
        Assert.Equal(DeletesAt(shown), DeletesAt(afterJob));
    }

    [FunctionalFact]
    public async Task GivenAPaidSubscriptionCancelledForItsPeriodsEnd_WhenItsEventNeverArrives_ThenItSyncsUntilMonetaSaysItEnded()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var device = await SignInDeviceAsync(server, identity);
        var key = await ContentKeyAsync(server, device.DeviceId);
        var periodEnd = Now.AddSeconds(1);
        var subscriptionId = await SubscriptionAsync(server, device.AccountId, SubscriptionStatus.Cancelled, periodEnd);

        // Act: past the end, Moneta's event is still awaited; a day after it, the job asks Moneta. The clock moves by
        // hours, and an access token lasts minutes: the device signs in again each time.
        _clock.Advance(TimeSpan.FromHours(1));
        device = await SignInDeviceAsync(server, identity);
        await RunAsync(server, "subscription-end");
        var waiting = await ReadSubscriptionAsync(server, device.Access.Token);
        var uploadWaiting = (await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [1], key)).Status;
        var callsWaiting = CallsFor(subscriptionId!);
        _clock.Advance(SubscriptionEndJob.EventGrace);
        device = await SignInDeviceAsync(server, identity);
        await RunAsync(server, "subscription-end");
        var ended = await ReadSubscriptionAsync(server, device.Access.Token);
        var uploadEnded = (await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [2], key)).Status;
        var (stored, account) = await StoredAsync(server, device.AccountId);

        // Assert
        Assert.Equal("Cancelled", StatusOf(waiting));
        Assert.True(waiting.GetProperty("subscription").GetProperty("active").GetBoolean());
        Assert.Null(DeletesAt(waiting));
        Assert.Equal(HttpStatusCode.OK, uploadWaiting);
        Assert.Empty(callsWaiting);

        // The scheduler may run the job too as the clock passes its hour: each run only reads Moneta's state.
        Assert.NotEmpty(CallsFor(subscriptionId!));
        Assert.All(CallsFor(subscriptionId!), call => Assert.Equal($"GET /subscriptions/{subscriptionId}", call));
        Assert.Equal("Ended", StatusOf(ended));
        Assert.Equal(periodEnd + s_retention, DeletesAt(ended));
        Assert.Equal(HttpStatusCode.PaymentRequired, uploadEnded);
        Assert.Equal(SubscriptionStatus.Ended, stored!.Status);
        Assert.Equal(periodEnd, stored.CurrentPeriodEndsAt);
        Assert.Equal(periodEnd + s_retention, account.VaultDeletesAt);
    }

    [FunctionalTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenACancelledSubscriptionMonetaHasNotEnded_WhenTheJobAsksIt_ThenItIsLeftAsItIs(bool unreachable)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await SubscriptionAsync(server, device.AccountId, SubscriptionStatus.Cancelled, Now.AddDays(-2));

        if (unreachable)
        {
            _moneta.Unavailable(FakeMoneta.Subscription);
        }
        else
        {
            _moneta.SubscriptionIs("Active");
        }

        // Act
        await RunAsync(server, "subscription-end");

        // Assert
        var (stored, account) = await StoredAsync(server, device.AccountId);
        Assert.Equal(SubscriptionStatus.Cancelled, stored!.Status);
        Assert.Null(account.VaultDeletesAt);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.DoesNotContain(_logs.Entries, entry => entry.ToString().Contains(stored.ProviderSubscriptionId!));
    }

    [FunctionalFact]
    public async Task GivenAGrantPastItsEndDate_WhenTheJobRunsTwice_ThenItIsEndedOnceAndTheVaultStaysDownloadable()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await SubscriptionAsync(server, device.AccountId, SubscriptionStatus.Active, Now.AddDays(1), SubscriptionSource.Grant);
        var (_, items) = await VaultWithItemsAsync(server, device);
        var grantEnd = Now.AddDays(-1);
        await SubscriptionAsync(server, device.AccountId, SubscriptionStatus.Active, grantEnd, SubscriptionSource.Grant);

        // Act
        await RunAsync(server, "subscription-end");
        var (first, firstAccount) = await StoredAsync(server, device.AccountId);
        await RunAsync(server, "subscription-end");
        var (second, secondAccount) = await StoredAsync(server, device.AccountId);

        // Assert
        Assert.Equal(SubscriptionStatus.Ended, first!.Status);
        Assert.Equal(grantEnd + s_retention, firstAccount.VaultDeletesAt);
        Assert.Equal(first.UpdatedAt, second!.UpdatedAt);
        Assert.Equal(firstAccount.VaultDeletesAt, secondAccount.VaultDeletesAt);
        // Syncing stops, the data does not: the feed and the downloads are served until the vault is deleted.
        var feed = await ChangesAsync(server, device.Access.Token);
        Assert.Equal(HttpStatusCode.OK, feed.Status);
        Assert.Equal(2, feed.Data.GetProperty("changes").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await DownloadAsync(server, device.Access.Token, items[0])).Status);
        Assert.Equal(HttpStatusCode.OK,
            (await SendAsync(server, HttpMethod.Get, "/api/vault", device.Access.Token)).Status);
    }

    [FunctionalTheory]
    [InlineData(SubscriptionStatus.PastDue)]
    [InlineData(SubscriptionStatus.Unpaid)]
    public async Task GivenAPastDueOrUnpaidSubscriptionWhoseEndNeverArrived_WhenTheJobRuns_ThenItEndsThenWithTheFull30Days(
        SubscriptionStatus status)
    {
        // Arrange: suspended for weeks, its period long over, and Moneta's event of its end lost.
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        var subscriptionId = await SubscriptionAsync(server, device.AccountId, status, Now.AddDays(-20));

        // Act
        await RunAsync(server, "subscription-end");

        // Assert: it ended at the run, not at its period's end, so the vault's 30 days start now.
        var (stored, account) = await StoredAsync(server, device.AccountId);
        Assert.Equal([$"GET /subscriptions/{subscriptionId}"], CallsFor(subscriptionId!));
        Assert.Equal(SubscriptionStatus.Ended, stored!.Status);
        Assert.Equal(Now, stored.CurrentPeriodEndsAt);
        Assert.Equal(Now + s_retention, account.VaultDeletesAt);
        var read = await ReadSubscriptionAsync(server, device.Access.Token);
        Assert.Equal("Ended", StatusOf(read));
        Assert.Equal(Now + s_retention, DeletesAt(read));
        Assert.Equal(HttpStatusCode.PaymentRequired,
            (await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [1], key)).Status);
    }

    [FunctionalTheory]
    [InlineData(SubscriptionStatus.PastDue, "PastDue", HttpStatusCode.OK)]
    [InlineData(SubscriptionStatus.PastDue, "Suspended", HttpStatusCode.OK)]
    [InlineData(SubscriptionStatus.Unpaid, "Suspended", HttpStatusCode.PaymentRequired)]
    public async Task GivenAnOverduePaymentMonetaStillHolds_WhenTheJobAsksIt_ThenItIsLeftAloneWithNoDeletionDate(
        SubscriptionStatus status, string monetaState, HttpStatusCode upload)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var key = await ContentKeyAsync(server, device.DeviceId);
        var subscriptionId = await SubscriptionAsync(server, device.AccountId, status, Now.AddDays(-5));
        _moneta.SubscriptionIs(monetaState);

        // Act
        await RunAsync(server, "subscription-end");

        // Assert
        var (stored, account) = await StoredAsync(server, device.AccountId);
        Assert.Equal([$"GET /subscriptions/{subscriptionId}"], CallsFor(subscriptionId!));
        Assert.Equal(status, stored!.Status);
        Assert.Null(account.VaultDeletesAt);
        var read = await ReadSubscriptionAsync(server, device.Access.Token);
        Assert.Equal(status.ToString(), StatusOf(read));
        Assert.Null(DeletesAt(read));
        Assert.Equal(upload, (await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [1], key)).Status);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.DoesNotContain(_logs.Entries, entry => entry.ToString().Contains(subscriptionId!));
        Assert.DoesNotContain(_logs.Entries, entry => entry.ToString().Contains(device.AccountId.ToString()));
    }

    [FunctionalFact]
    public async Task GivenAnActivePaidSubscriptionADayPastItsPeriod_WhenTheJobRuns_ThenMonetaIsNotAsked()
    {
        // Arrange: a renewal whose event is late is Moneta's to tell, never the job's to read back.
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var subscriptionId = await SubscriptionAsync(server, device.AccountId, SubscriptionStatus.Active,
            Now.AddDays(-2));

        // Act
        await RunAsync(server, "subscription-end");

        // Assert
        var (stored, account) = await StoredAsync(server, device.AccountId);
        Assert.Empty(CallsFor(subscriptionId!));
        Assert.Equal(SubscriptionStatus.Active, stored!.Status);
        Assert.Null(account.VaultDeletesAt);
    }

    [FunctionalFact]
    public async Task GivenAnEndedSubscription_WhenTheUserSubscribesAgainWithin30Days_ThenTheDateIsClearedAndTheVaultKept()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await SubscriptionAsync(server, device.AccountId, SubscriptionStatus.Active, Now.AddDays(1), SubscriptionSource.Grant);
        var (key, _) = await VaultWithItemsAsync(server, device);
        await SubscriptionAsync(server, device.AccountId, SubscriptionStatus.Cancelled, Now.AddDays(-29));
        await RunAsync(server, "subscription-end");
        Assert.Equal(Now.AddDays(1), DeletesAt(await ReadSubscriptionAsync(server, device.Access.Token)));

        // Act: a new checkout, as Moneta's event tells of it.
        var subscriptionId = NewId("sub");
        Assert.Equal(HttpStatusCode.OK, (await MonetaEvents.PostAsync(server, MonetaEvents.Envelope("subscription.created",
            Subscription(subscriptionId, device.AccountId, periodEndsAt: Now.AddMonths(1)), Now), Now, Token)).StatusCode);
        await RunAsync(server, "ended-vault-deletion");
        var read = await ReadSubscriptionAsync(server, device.Access.Token);
        // Even a deletion date left behind is not acted on: the job checks the subscription again before deleting.
        await QueryDatabaseAsync(server, database => database.Accounts.Where(x => x.PublicId == device.AccountId)
            .ExecuteUpdateAsync(x => x.SetProperty(a => a.VaultDeletesAt, Now.AddSeconds(-1)), Token));
        await RunAsync(server, "ended-vault-deletion");

        // Assert
        Assert.Equal("Active", StatusOf(read));
        Assert.Null(DeletesAt(read));
        Assert.Equal((2, 1, 2, 1), await VaultRowsAsync(server, device.AccountId));
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [3], key)).Status);
    }

    [FunctionalFact]
    public async Task GivenAVaultKept30DaysAfterTheEnd_WhenTheDeletionJobRuns_ThenItsItemsKeysAndFilesAreGoneAndTheAccountStays()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var other = await SignInDeviceAsync(server);
        await SubscriptionAsync(server, other.AccountId, SubscriptionStatus.Active, Now.AddDays(1), SubscriptionSource.Grant);
        await VaultWithItemsAsync(server, other);
        await SubscriptionAsync(server, device.AccountId, SubscriptionStatus.Active, Now.AddDays(1), SubscriptionSource.Grant);
        await VaultWithItemsAsync(server, device);
        Assert.Equal(2, StoredFiles(device.AccountId).Length);
        await SubscriptionAsync(server, device.AccountId, SubscriptionStatus.Cancelled, Now.AddDays(-30));
        await RunAsync(server, "subscription-end");

        // Act
        await RunAsync(server, "ended-vault-deletion");
        await RunAsync(server, "ended-vault-deletion");

        // Assert
        var (stored, account) = await StoredAsync(server, device.AccountId);
        Assert.Equal((0, 0, 0, 1), await VaultRowsAsync(server, device.AccountId));
        Assert.Empty(StoredFiles(device.AccountId));
        Assert.Equal(0, account.StoredBytes);
        Assert.Null(account.VaultDeletesAt);
        Assert.Equal(Now, account.VaultDeletedAt);
        Assert.Equal(SubscriptionStatus.Ended, stored!.Status);
        // Another account's vault is not touched.
        Assert.Equal((2, 1, 2, 1), await VaultRowsAsync(server, other.AccountId));
        Assert.Equal(2, StoredFiles(other.AccountId).Length);
        // The account stays: its device is still signed in, and is told the vault is gone rather than never made.
        var read = await ReadSubscriptionAsync(server, device.Access.Token);
        Assert.Equal(Now, read.GetProperty("vaultDeletedAt").GetDateTimeOffset());
        var vault = await SendAsync(server, HttpMethod.Get, "/api/vault", device.Access.Token);
        Assert.Equal(HttpStatusCode.Gone, vault.Status);
        Assert.Equal(VaultMessages.VaultDeleted, vault.Body.GetProperty("errors")[0].GetString());
        Assert.Equal(Now, vault.Body.GetProperty("data").GetProperty("vaultDeletedAt").GetDateTimeOffset());
        var feed = await ChangesAsync(server, device.Access.Token);
        Assert.Equal(HttpStatusCode.Gone, feed.Status);
        Assert.Equal([VaultMessages.VaultDeleted], feed.Errors);
        Assert.Equal(HttpStatusCode.Gone, (await SendAsync(server, HttpMethod.Get, "/api/keys", device.Access.Token)).Status);
        Assert.DoesNotContain(_logs.Entries, entry => entry.ToString().Contains(device.AccountId.ToString()));
    }

    [FunctionalFact]
    public async Task GivenADeletedVault_WhenADeviceUploadsItAgain_ThenItNeedsASubscriptionAndThenSyncsAtItsKeyVersion()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await SubscriptionAsync(server, device.AccountId, SubscriptionStatus.Active, Now.AddDays(1), SubscriptionSource.Grant);
        await VaultWithItemsAsync(server, device);
        await SubscriptionAsync(server, device.AccountId, SubscriptionStatus.Cancelled, Now.AddDays(-30));
        await RunAsync(server, "subscription-end");
        await RunAsync(server, "ended-vault-deletion");
        var key = Guid.NewGuid();

        // Act
        var created = await SendAsync(server, HttpMethod.Post, "/api/vault", device.Access.Token, NewVault(key));
        var unsubscribed = await SendAsync(server, HttpMethod.Post, "/api/vault", device.Access.Token, NewVault(key, 2));
        await SubscriptionAsync(server, device.AccountId, SubscriptionStatus.Active, Now.AddMonths(1));
        var uploaded = await SendAsync(server, HttpMethod.Post, "/api/vault", device.Access.Token, NewVault(key, 2));
        var again = await SendAsync(server, HttpMethod.Post, "/api/vault", device.Access.Token, NewVault(Guid.NewGuid(), 2));

        // Assert: a new vault, which names no key version, never takes the deleted one's place.
        Assert.Equal(HttpStatusCode.Gone, created.Status);
        Assert.Equal(HttpStatusCode.PaymentRequired, unsubscribed.Status);
        Assert.Equal(VaultMessages.SubscriptionRequiredToUpload, unsubscribed.Body.GetProperty("errors")[0].GetString());
        Assert.Equal(HttpStatusCode.Created, uploaded.Status);
        // A second device uploading it too finds it there.
        Assert.Equal(HttpStatusCode.Conflict, again.Status);
        var vault = await SendAsync(server, HttpMethod.Get, "/api/vault", device.Access.Token);
        Assert.Equal(HttpStatusCode.OK, vault.Status);
        Assert.Equal(2, vault.Body.GetProperty("data").GetProperty("vaultKeyVersion").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await ChangesAsync(server, device.Access.Token)).Status);
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(server, device.Access.Token, Guid.NewGuid(), [4], key)).Status);
        var (_, account) = await StoredAsync(server, device.AccountId);
        Assert.Null(account.VaultDeletedAt);
    }

    [FunctionalFact]
    public async Task GivenAnAccountClosedWhileItsVaultWaitsForDeletion_WhenTheDeletionJobRuns_ThenThereIsNothingLeftToDelete()
    {
        // Arrange
        // Heimdall's tokens are valid from the second they are signed in, on this computer's clock: the server's must
        // not read them before that, or the closing's re-authentication finds its token not yet valid.
        _clock.SetUtcNow(DateTimeOffset.UtcNow.AddSeconds(30));
        var server = Start();
        var email = $"ada.{Guid.NewGuid():N}@example.com";
        Fixture.Heimdall.AddPerson(email, Password, name: "Ada Lovelace");
        var key = Convert.ToBase64String(Enumerable.Repeat((byte)5, 32).ToArray());
        var signIn = await server.Client.PostAsJsonAsync("/api/auth/login", new Dictionary<string, object?>
        {
            ["email"] = email,
            ["password"] = Password,
            ["device"] = new Dictionary<string, object?>
            {
                ["name"] = "Ada's laptop",
                ["platform"] = "Linux",
                ["client"] = "App",
                ["encryptionPublicKey"] = key,
                ["signingPublicKey"] = key
            }
        }, Token);
        var session = JsonDocument.Parse(await signIn.Content.ReadAsStringAsync(Token)).RootElement.GetProperty("data");
        var token = session.GetProperty("accessToken").GetString()!;
        var accountId = session.GetProperty("accountId").GetGuid();
        await SubscriptionAsync(server, accountId, SubscriptionStatus.Ended, Now.AddDays(-31));
        await QueryDatabaseAsync(server, database => database.Accounts.Where(x => x.PublicId == accountId)
            .ExecuteUpdateAsync(x => x.SetProperty(a => a.VaultDeletesAt, Now.AddDays(-1)), Token));

        // Act
        var closed = await SendAsync(server, HttpMethod.Delete, "/api/accounts/me", token, new { password = Password });
        await RunAsync(server, "ended-vault-deletion");

        // Assert: closing deleted everything at once (UC-08); the job finds no account to delete.
        Assert.Equal(HttpStatusCode.OK, closed.Status);
        Assert.Equal(0, await QueryDatabaseAsync(server, database =>
            database.Accounts.CountAsync(x => x.PublicId == accountId, Token)));
        Assert.DoesNotContain(_logs.Entries, entry => entry.ToString().Contains("Could not"));
    }
}
