using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sessions;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Security;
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

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-14, end to end on the server: devices of one account signed in on the real database list each other through
///     <c>GET /api/devices</c> and remove each other through <c>DELETE /api/devices/{id}</c> (FR-DV-01 to FR-DV-03). A
///     removed device's tokens stop working at once, it is told <c>DeviceSignedOut</c> on its live connection, which
///     closes, and the keys it held are recorded as due to be replaced (FR-VK-19, FR-VK-20).
/// </summary>
public class DevicesControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string DevicesRoute = "/api/devices";
    private const string RenewRoute = "/api/sessions/renew";
    private const string ProtectedRoute = "/hubs/sync/negotiate?negotiateVersion=1";

    private readonly RecordingLoggerProvider _logs = new();

    private WebApiHost<Program> Start(Action<WebApiHostOptions>? configure = null) => StartServer(options =>
    {
        options.LoggerProviders.Add(_logs);
        configure?.Invoke(options);
    });

    private static async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> SendAsync(
        WebApiHost<Program> server, HttpMethod method, string route, string? accessToken)
    {
        using var request = new HttpRequestMessage(method, route);

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        var response = await server.Client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);

        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement, response);
    }

    private static Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> ListAsync(
        WebApiHost<Program> server, string? accessToken) => SendAsync(server, HttpMethod.Get, DevicesRoute, accessToken);

    private static Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> RemoveAsync(
        WebApiHost<Program> server, string? accessToken, Guid deviceId) =>
        SendAsync(server, HttpMethod.Delete, $"{DevicesRoute}/{deviceId}", accessToken);

    private static async Task<HttpStatusCode> CallProtectedAsync(WebApiHost<Program> server, string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ProtectedRoute);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        return (await server.Client.SendAsync(request, Token)).StatusCode;
    }

    private static async Task<(HttpStatusCode Status, string? Access, string? Renewal)> RenewAsync(
        WebApiHost<Program> server, string renewalToken)
    {
        var response = await server.Client.PostAsJsonAsync(RenewRoute, new { renewalToken }, Token);

        if (response.StatusCode != HttpStatusCode.OK)
        {
            return (response.StatusCode, null, null);
        }

        var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)).RootElement.GetProperty("data");

        return (response.StatusCode, data.GetProperty("accessToken").GetString(),
            data.GetProperty("renewalToken").GetString());
    }

    private static List<string?> Errors(JsonElement body) =>
        [.. body.GetProperty("errors").EnumerateArray().Select(error => error.GetString())];

    private static Task<Device> StoredAsync(WebApiHost<Program> server, Guid deviceId) =>
        QueryDatabaseAsync(server, database => database.Devices.AsNoTracking()
            .Include(x => x.Session)
            .Include(x => x.KeyGrants)
            .SingleAsync(x => x.PublicId == deviceId, Token));

    private static Task<List<PendingKeyReplacement>> DueAsync(WebApiHost<Program> server, Guid accountId) =>
        QueryDatabaseAsync(server, database => database.Set<PendingKeyReplacement>().AsNoTracking()
            .Where(x => x.Account.PublicId == accountId)
            .ToListAsync(Token));

    private static async Task<string> AgentTokenAsync(WebApiHost<Program> server, SignedInDevice device)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await database.Devices.SingleAsync(x => x.PublicId == device.DeviceId, Token);
        stored.Kind = DeviceKind.Agent;
        await database.SaveChangesAsync(Token);

        return scope.ServiceProvider.GetRequiredService<IAccessTokenIssuer>()
            .Issue(new DeviceSessionIdentity(device.AccountId, device.DeviceId, DeviceKind.Agent)).Token;
    }

    /// <summary>Gives the account a vault and seals its vault key to <paramref name="device" />, as pairing does.</summary>
    private static async Task HoldsTheVaultKeyAsync(WebApiHost<Program> server, SignedInDevice device)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await database.Devices.SingleAsync(x => x.PublicId == device.DeviceId, Token);

        if (!await database.VaultEnvelopes.AnyAsync(x => x.AccountId == stored.AccountId, Token))
        {
            database.VaultEnvelopes.Add(new VaultEnvelope
            {
                AccountId = stored.AccountId,
                Kind = VaultEnvelopeKind.Passphrase,
                WrappedKey = [.. Enumerable.Repeat((byte)1, 73)],
                Salt = [.. Enumerable.Repeat((byte)2, 16)],
                OpsLimit = 3,
                MemLimit = 268435456L,
                UpdatedAt = DateTimeOffset.UtcNow
            });
        }

        database.DeviceKeyGrants.Add(new DeviceKeyGrant
        {
            DeviceId = stored.Id,
            Kind = DeviceKeyGrantKind.VaultKey,
            SealedKey = [.. Enumerable.Repeat((byte)3, 80)]
        });
        await database.SaveChangesAsync(Token);
    }

    /// <summary>Gives the account a project's content key and seals it to the agent device <paramref name="device" />.</summary>
    private static async Task<Guid> HoldsAProjectKeyAsync(WebApiHost<Program> server, SignedInDevice device)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await database.Devices.SingleAsync(x => x.PublicId == device.DeviceId, Token);
        var key = new ContentKey
        {
            PublicId = Guid.NewGuid(),
            AccountId = stored.AccountId,
            Kind = ContentKeyKind.Project,
            WrappedKey = [.. Enumerable.Repeat((byte)4, 73)]
        };
        database.ContentKeys.Add(key);
        await database.SaveChangesAsync(Token);
        database.DeviceKeyGrants.Add(new DeviceKeyGrant
        {
            DeviceId = stored.Id,
            Kind = DeviceKeyGrantKind.ContentKey,
            ContentKeyId = key.Id,
            SealedKey = [.. Enumerable.Repeat((byte)5, 80)]
        });
        await database.SaveChangesAsync(Token);

        return key.PublicId;
    }

    private static HubConnection Connect(WebApiHost<Program> server, string token) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(server.Server.BaseAddress, SyncHub.Path), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();

    private void NothingSecretWasLogged(params string[] values) =>
        Assert.All(_logs.Entries, entry => Assert.All(values, value =>
            Assert.False(entry.ToString().Contains(value, StringComparison.Ordinal),
                "A log entry holds a token or an identifier.")));

    [FunctionalFact]
    public async Task GivenTwoDevicesOfAnAccount_WhenOneListsTheDevices_ThenItSeesBothWithTheirDetailsAndItselfMarked()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var first = await SignInDeviceAsync(server, identity);
        var second = await SignInDeviceAsync(server, identity);
        await SignInDeviceAsync(server);

        // Act
        var (status, body, response) = await ListAsync(server, second.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var data = body.GetProperty("data");
        var devices = data.GetProperty("devices").EnumerateArray().ToList();
        Assert.Equal([first.DeviceId, second.DeviceId], devices.Select(x => x.GetProperty("id").GetGuid()));
        Assert.Equal([false, true], devices.Select(x => x.GetProperty("current").GetBoolean()));
        var listed = devices[1];
        Assert.Equal("Functional test device", listed.GetProperty("name").GetString());
        Assert.Equal("Linux", listed.GetProperty("platform").GetString());
        Assert.Equal("Cli", listed.GetProperty("client").GetString());
        Assert.Equal("Full", listed.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("projects").ValueKind);
        Assert.True(listed.GetProperty("signedInAt").GetDateTimeOffset() <= DateTimeOffset.UtcNow);
        Assert.True(listed.GetProperty("lastActiveAt").GetDateTimeOffset() <= DateTimeOffset.UtcNow);
        Assert.Equal(Convert.ToBase64String(Enumerable.Repeat((byte)6, 32).ToArray()),
            listed.GetProperty("encryptionPublicKey").GetString());
        Assert.False(data.GetProperty("keyReplacement").GetProperty("due").GetBoolean());
    }

    [FunctionalFact]
    public async Task GivenNoValidAccessToken_WhenTheDevicesAreListedOrOneIsRemoved_ThenItIs401()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var list = await ListAsync(server, null);
        var remove = await RemoveAsync(server, "forged.token.value", device.DeviceId);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, list.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, remove.Status);
        Assert.Null((await StoredAsync(server, device.DeviceId)).Session.EndedAt);
    }

    [FunctionalFact]
    public async Task GivenAnotherDeviceHoldingTheVaultKey_WhenItIsRemoved_ThenItsTokensStopItsGrantsGoAndTheVaultKeyIsDue()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var remover = await SignInDeviceAsync(server, identity);
        var removed = await SignInDeviceAsync(server, identity);
        await HoldsTheVaultKeyAsync(server, removed);

        // Act
        var (status, body, _) = await RemoveAsync(server, remover.Access.Token, removed.DeviceId);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal([DeviceMessages.DeviceRemoved], body.GetProperty("messages").EnumerateArray().Select(x => x.GetString()));
        var data = body.GetProperty("data");
        Assert.Equal(removed.DeviceId, data.GetProperty("deviceId").GetGuid());
        Assert.True(data.GetProperty("keyReplacement").GetProperty("vaultKey").GetBoolean());
        Assert.True(data.GetProperty("keyReplacement").GetProperty("due").GetBoolean());
        var stored = await StoredAsync(server, removed.DeviceId);
        Assert.NotNull(stored.Session.EndedAt);
        Assert.Empty(stored.KeyGrants);
        Assert.True(Assert.Single(await DueAsync(server, removed.AccountId)).IsVaultKey);
        // Its access token has not expired, yet it no longer works; nor does its renewal token (step 5).
        Assert.Equal(HttpStatusCode.Unauthorized, await CallProtectedAsync(server, removed.Access.Token));
        Assert.Equal(HttpStatusCode.Unauthorized, (await RenewAsync(server, removed.Renewal.Token)).Status);
        Assert.Equal(HttpStatusCode.OK, await CallProtectedAsync(server, remover.Access.Token));
        // It is off the list, and every full device learns the vault key is due.
        var list = (await ListAsync(server, remover.Access.Token)).Body.GetProperty("data");
        Assert.Equal([remover.DeviceId],
            list.GetProperty("devices").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()));
        Assert.True(list.GetProperty("keyReplacement").GetProperty("vaultKey").GetBoolean());
        NothingSecretWasLogged(removed.Access.Token, removed.Renewal.Token, remover.Access.Token,
            identity.ToString(), removed.AccountId.ToString());
    }

    [FunctionalFact]
    public async Task GivenADeviceThatUploaded_WhenItIsRemoved_ThenItsRemovalRevisionIsRecordedAndListedWithItsSigningKey()
    {
        // Arrange: the device to remove writes revisions 1 and 2, the remover revision 3.
        var server = Start();
        var identity = Guid.NewGuid();
        var remover = await SignInDeviceAsync(server, identity);
        var removed = await SignInDeviceAsync(server, identity);
        var key = await ItemRequests.ContentKeyAsync(server, remover.DeviceId);
        var written = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK,
            (await ItemRequests.UploadAsync(server, removed.Access.Token, Guid.NewGuid(), [1], key)).Status);
        Assert.Equal(HttpStatusCode.OK,
            (await ItemRequests.UploadAsync(server, removed.Access.Token, written, [2], key)).Status);
        Assert.Equal(HttpStatusCode.OK,
            (await ItemRequests.UploadAsync(server, remover.Access.Token, Guid.NewGuid(), [3], key)).Status);

        // Act
        var (status, _, _) = await RemoveAsync(server, remover.Access.Token, removed.DeviceId);

        // Assert: the removal took the account's last revision number in its own transaction.
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(3, (await StoredAsync(server, removed.DeviceId)).RemovedAtRevision);
        // Its token uploads nothing more, and every device, an agent included, learns the bound with its signing key.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await ItemRequests.UploadAsync(server, removed.Access.Token, written, [4], key, baseRevision: 2)).Status);
        var agent = await SignInDeviceAsync(server, identity);
        foreach (var token in new[] { remover.Access.Token, await AgentTokenAsync(server, agent) })
        {
            var data = (await ListAsync(server, token)).Body.GetProperty("data");
            Assert.DoesNotContain(removed.DeviceId,
                data.GetProperty("devices").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()));
            var signer = Assert.Single(data.GetProperty("removedSigners").EnumerateArray());
            Assert.Equal(removed.DeviceId, signer.GetProperty("id").GetGuid());
            Assert.Equal("Full", signer.GetProperty("kind").GetString());
            Assert.Equal(3, signer.GetProperty("removedAtRevision").GetInt64());
            Assert.False(string.IsNullOrEmpty(signer.GetProperty("signingPublicKey").GetString()));
        }
    }

    [FunctionalFact]
    public async Task GivenADeviceThatUploadedAndSignedOut_WhenTheDevicesAreListed_ThenItIsARemovedSignerUpToItsLastRevision()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var lister = await SignInDeviceAsync(server, identity);
        var leaver = await SignInDeviceAsync(server, identity);
        var key = await ItemRequests.ContentKeyAsync(server, lister.DeviceId);
        await ItemRequests.UploadAsync(server, leaver.Access.Token, Guid.NewGuid(), [1], key);
        await ItemRequests.UploadAsync(server, lister.Access.Token, Guid.NewGuid(), [2], key);
        Assert.Equal(HttpStatusCode.OK,
            (await SendAsync(server, HttpMethod.Delete, "/api/sessions/current", leaver.Access.Token)).Status);

        // Act
        var data = (await ListAsync(server, lister.Access.Token)).Body.GetProperty("data");

        // Assert: a sign-out records no number, so the last current revision it signed bounds it.
        var signer = Assert.Single(data.GetProperty("removedSigners").EnumerateArray());
        Assert.Equal(leaver.DeviceId, signer.GetProperty("id").GetGuid());
        Assert.Equal(1, signer.GetProperty("removedAtRevision").GetInt64());
    }

    [FunctionalFact]
    public async Task GivenAnAgentDeviceWithAProject_WhenAFullDeviceListsAndRemovesIt_ThenItSeesItsProjectAndThatKeyIsDue()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var remover = await SignInDeviceAsync(server, identity);
        var agent = await SignInDeviceAsync(server, identity);
        await AgentTokenAsync(server, agent);
        var project = await HoldsAProjectKeyAsync(server, agent);

        // Act
        var list = (await ListAsync(server, remover.Access.Token)).Body.GetProperty("data");
        var (status, body, _) = await RemoveAsync(server, remover.Access.Token, agent.DeviceId);

        // Assert
        var listed = list.GetProperty("devices").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == agent.DeviceId);
        Assert.Equal("Agent", listed.GetProperty("kind").GetString());
        Assert.Equal([project], listed.GetProperty("projects").EnumerateArray().Select(x => x.GetGuid()));
        Assert.Equal(HttpStatusCode.OK, status);
        var due = body.GetProperty("data").GetProperty("keyReplacement");
        Assert.False(due.GetProperty("vaultKey").GetBoolean());
        Assert.Equal([project], due.GetProperty("contentKeyIds").EnumerateArray().Select(x => x.GetGuid()));
        Assert.Empty((await StoredAsync(server, agent.DeviceId)).KeyGrants);
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItListsTheDevices_ThenItSeesThemButNoKeyReplacement()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var full = await SignInDeviceAsync(server, identity);
        var agent = await SignInDeviceAsync(server, identity);
        var agentToken = await AgentTokenAsync(server, agent);

        // Act
        var (status, body, _) = await ListAsync(server, agentToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        var data = body.GetProperty("data");
        Assert.Equal([full.DeviceId, agent.DeviceId],
            data.GetProperty("devices").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()));
        Assert.Equal(JsonValueKind.Null, data.GetProperty("keyReplacement").ValueKind);
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItRemovesAnotherDevice_ThenItIs403AndNothingChanges()
    {
        // Arrange (AF-04)
        var server = Start();
        var identity = Guid.NewGuid();
        var full = await SignInDeviceAsync(server, identity);
        var agentToken = await AgentTokenAsync(server, await SignInDeviceAsync(server, identity));

        // Act
        var (status, body, _) = await RemoveAsync(server, agentToken, full.DeviceId);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal([DeviceMessages.AgentDeviceCannotRemove], Errors(body));
        Assert.Null((await StoredAsync(server, full.DeviceId)).Session.EndedAt);
    }

    [FunctionalFact]
    public async Task GivenTheCallingDevice_WhenItRemovesItself_ThenItIs409AndItStaysSignedIn()
    {
        // Arrange (AF-01)
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, body, _) = await RemoveAsync(server, device.Access.Token, device.DeviceId);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal([DeviceMessages.CurrentDeviceCannotBeRemoved], Errors(body));
        Assert.Equal(HttpStatusCode.OK, await CallProtectedAsync(server, device.Access.Token));
    }

    [FunctionalFact]
    public async Task GivenAnotherAccountsDeviceOrNone_WhenRemoved_ThenBothAre404AlikeAndNothingChanges()
    {
        // Arrange (AF-02)
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var stranger = await SignInDeviceAsync(server);

        // Act
        var theirs = await RemoveAsync(server, device.Access.Token, stranger.DeviceId);
        var none = await RemoveAsync(server, device.Access.Token, Guid.NewGuid());

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, theirs.Status);
        Assert.Equal(HttpStatusCode.NotFound, none.Status);
        Assert.Equal(Errors(none.Body), Errors(theirs.Body));
        Assert.Equal([DeviceMessages.DeviceNotFound], Errors(theirs.Body));
        Assert.Equal(HttpStatusCode.OK, await CallProtectedAsync(server, stranger.Access.Token));
    }

    [FunctionalFact]
    public async Task GivenADeviceAlreadyRemoved_WhenRemovedAgain_ThenItReadsAsRemoved()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var remover = await SignInDeviceAsync(server, identity);
        var removed = await SignInDeviceAsync(server, identity);
        Assert.Equal(HttpStatusCode.OK, (await RemoveAsync(server, remover.Access.Token, removed.DeviceId)).Status);
        var endedAt = (await StoredAsync(server, removed.DeviceId)).Session.EndedAt;

        // Act
        var (status, _, _) = await RemoveAsync(server, remover.Access.Token, removed.DeviceId);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(endedAt, (await StoredAsync(server, removed.DeviceId)).Session.EndedAt);
    }

    [FunctionalFact]
    public async Task GivenAnAccountThatSpentItsBudget_WhenItRemovesAnotherDevice_ThenItIs429WithRetryAfter()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_TARGET_PERMIT_LIMIT", "2");
        Env.Set("MOSAIC_RATE_LIMIT_TARGET_WINDOW_SECONDS", "300");
        var server = Start();
        var identity = Guid.NewGuid();
        var remover = await SignInDeviceAsync(server, identity);
        var spared = await SignInDeviceAsync(server, identity);
        await RemoveAsync(server, remover.Access.Token, (await SignInDeviceAsync(server, identity)).DeviceId);
        await RemoveAsync(server, remover.Access.Token, (await SignInDeviceAsync(server, identity)).DeviceId);

        // Act
        var (status, body, response) = await RemoveAsync(server, remover.Access.Token, spared.DeviceId);

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal([IdentityMessages.TooManyAttempts], Errors(body));
        Assert.Equal(TimeSpan.FromSeconds(300), response.Headers.RetryAfter!.Delta);
        Assert.Null((await StoredAsync(server, spared.DeviceId)).Session.EndedAt);
    }

    [FunctionalFact]
    public async Task GivenTheRemovedDeviceConnectedLive_WhenItIsRemoved_ThenItIsToldDeviceSignedOutAndDisconnectedAndTheOtherStays()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var remover = await SignInDeviceAsync(server, identity);
        var removed = await SignInDeviceAsync(server, identity);
        await using var removedConnection = Connect(server, removed.Access.Token);
        await using var removerConnection = Connect(server, remover.Access.Token);
        var told = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var removerTold = false;
        removedConnection.On<JsonElement>(SyncHubLiveConnections.DeviceSignedOut, payload => told.TrySetResult(payload));
        removerConnection.On<JsonElement>(SyncHubLiveConnections.DeviceSignedOut, _ => removerTold = true);
        removedConnection.Closed += _ =>
        {
            closed.TrySetResult();

            return Task.CompletedTask;
        };
        await removedConnection.StartAsync(Token);
        await removerConnection.StartAsync(Token);
        // The hub records the connections once they are connected: the removal closes them after that.
        var connections = server.Services.GetRequiredService<SyncHubConnections>();
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline && connections.Of(removed.AccountId).Count < 2)
        {
            await Task.Delay(50, Token);
        }

        // Act
        var (status, _, _) = await RemoveAsync(server, remover.Access.Token, removed.DeviceId);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        var payload = await told.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Equal(SyncHubLiveConnections.DeviceRemoved, payload.GetProperty("reason").GetString());
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Equal(HubConnectionState.Disconnected, removedConnection.State);
        Assert.Empty(connections.Of(removed.AccountId, removed.DeviceId));
        Assert.Equal(HubConnectionState.Connected, removerConnection.State);
        Assert.Single(connections.Of(remover.AccountId, remover.DeviceId));
        Assert.False(removerTold);
        // Reconnecting with its access token is refused.
        await using var again = Connect(server, removed.Access.Token);
        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => again.StartAsync(Token));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenARenewalReadBeforeTheRemoval_WhenItIsSavedAfterIt_ThenItIsRefusedAndTheDeviceStaysRemoved()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var remover = await SignInDeviceAsync(server, identity);
        var removed = await SignInDeviceAsync(server, identity);
        await using var scope = server.Services.CreateAsyncScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAsyncRepository<DeviceSession, long>>();
        var stale = await sessions.Query().Include(x => x.Device).ThenInclude(x => x.Account)
            .SingleAsync(x => x.Device.PublicId == removed.DeviceId, Token);
        Assert.Equal(HttpStatusCode.OK, (await RemoveAsync(server, remover.Access.Token, removed.DeviceId)).Status);

        // Act
        stale.Renew(new RenewalGrant(RenewalTokens.HashOf("a-renewal-that-raced-the-removal-0123456789ab"),
            DateTimeOffset.UtcNow.AddDays(30)), DateTimeOffset.UtcNow);
        var saved = await sessions.UpdateAsync(stale, Token);

        // Assert
        Assert.False(saved.Success);
        Assert.Contains(RelationalErrors.ConcurrencyMessage, saved.Errors);
        Assert.NotNull((await StoredAsync(server, removed.DeviceId)).Session.EndedAt);
    }

    [FunctionalFact]
    public async Task GivenARenewalRacingTheRemoval_WhenBothRunAtOnce_ThenTheDeviceEndsRemovedWhicheverWins()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var remover = await SignInDeviceAsync(server, identity);

        for (var round = 0; round < 5; round++)
        {
            var removed = await SignInDeviceAsync(server, identity);

            // Act
            var renewal = RenewAsync(server, removed.Renewal.Token);
            var removal = RemoveAsync(server, remover.Access.Token, removed.DeviceId);
            await Task.WhenAll(renewal, removal);

            // Assert: the removal is saved, before or after the renewal, and nothing the renewal gave works afterwards.
            Assert.Equal(HttpStatusCode.OK, removal.Result.Status);
            Assert.NotNull((await StoredAsync(server, removed.DeviceId)).Session.EndedAt);
            var (status, access, renewed) = renewal.Result;

            if (status == HttpStatusCode.OK)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, await CallProtectedAsync(server, access!));
                Assert.Equal(HttpStatusCode.Unauthorized, (await RenewAsync(server, renewed!)).Status);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Unauthorized, status);
            }
        }
    }

    [FunctionalFact]
    public async Task GivenADeviceLastActiveAWhileAgo_WhenItConnectsLive_ThenItsLastActivityIsRecordedOncePerGranularity()
    {
        // Arrange: a whole second, which the database stores to the microsecond as it is.
        var now = DateTimeOffset.UtcNow;
        var clock = new FakeTimeProvider(now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond)));
        var server = Start(options => options.TimeProvider = clock);
        var device = await SignInDeviceAsync(server);
        var signedInAt = (await StoredAsync(server, device.DeviceId)).LastActiveAt;
        clock.Advance(DeviceActivity.Granularity + TimeSpan.FromMinutes(1));
        var connectedAt = clock.GetUtcNow();

        // Act
        await using (var connection = Connect(server, device.Access.Token))
        {
            await connection.StartAsync(Token);
            var deadline = DateTime.UtcNow.AddSeconds(10);

            while (DateTime.UtcNow < deadline && (await StoredAsync(server, device.DeviceId)).LastActiveAt == signedInAt)
            {
                await Task.Delay(50, Token);
            }
        }

        clock.Advance(TimeSpan.FromMinutes(1));
        await using (var again = Connect(server, device.Access.Token))
        {
            await again.StartAsync(Token);
            await Task.Delay(300, Token);
        }

        // Assert
        Assert.Equal(connectedAt, (await StoredAsync(server, device.DeviceId)).LastActiveAt);
        var listed = (await ListAsync(server, device.Access.Token)).Body.GetProperty("data").GetProperty("devices")[0];
        Assert.Equal(connectedAt, listed.GetProperty("lastActiveAt").GetDateTimeOffset());
    }

    [FunctionalFact]
    public async Task GivenKeysDueOnAnAccount_WhenTheAccountIsDeleted_ThenTheyGoWithIt()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var remover = await SignInDeviceAsync(server, identity);
        var removed = await SignInDeviceAsync(server, identity);
        await HoldsTheVaultKeyAsync(server, removed);
        await RemoveAsync(server, remover.Access.Token, removed.DeviceId);
        var due = Assert.Single(await DueAsync(server, remover.AccountId));

        // Act
        await QueryDatabaseAsync(server, database =>
            database.Accounts.Where(x => x.PublicId == remover.AccountId).ExecuteDeleteAsync(Token));

        // Assert
        Assert.False(await QueryDatabaseAsync(server, database =>
            database.Set<PendingKeyReplacement>().AnyAsync(x => x.Id == due.Id, Token)));
    }
}
