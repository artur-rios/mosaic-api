using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Moving;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-59, end to end on the server: after a device is removed, a full device claims the key replacement, replaces the
///     vault key with both envelopes, every content key wrapped again and a successor for each key due, sealed to the
///     remaining devices; the other devices read the new keys; uploads with a replaced key are refused; a key is retired
///     once nothing kept uses it. Two devices never replace at once; removed devices take no part; nothing is logged.
/// </summary>
public class KeysControllerReplaceTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private readonly RecordingLoggerProvider _logs = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly RecordingLiveConnections _live = new();

    private WebApiHost<Program> Start() => StartServer(options =>
    {
        options.LoggerProviders.Add(_logs);
        options.TimeProvider = _clock;
        options.ConfigureServices = services =>
        {
            services.RemoveAll<ILiveConnections>();
            services.AddSingleton<ILiveConnections>(_live);
        };
    });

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

    private static Dictionary<string, object?> Key(Guid id, string kind, Guid? replaces = null) => new()
    {
        ["id"] = id.ToString(),
        ["kind"] = kind,
        ["wrappedKey"] = RandomBytes(73),
        ["replaces"] = replaces?.ToString()
    };

    private static Dictionary<string, object?> Seal(Guid deviceId, Guid? contentKeyId) => new()
    {
        ["deviceId"] = deviceId.ToString(),
        ["contentKeyId"] = contentKeyId?.ToString(),
        ["sealedKey"] = RandomBytes(120)
    };

    private static async Task<Answer> SendAsync(WebApiHost<Program> server, HttpMethod method, string route,
        string? accessToken, object? body = null)
    {
        using var request = new HttpRequestMessage(method, route);

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        var response = await server.Client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);

        return new Answer(response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private sealed record Answer(HttpStatusCode Status, JsonElement Body)
    {
        public JsonElement Data => Body.GetProperty("data");

        public List<string?> Errors => [.. Body.GetProperty("errors").EnumerateArray().Select(x => x.GetString())];
    }

    /// <summary>
    ///     An account with a vault, a personal and a project key: two full devices, an agent device holding the project's
    ///     key, and a third full device that the first removes.
    /// </summary>
    private async Task<Vault> VaultAsync(WebApiHost<Program> server, bool removeAgentInstead = false)
    {
        var identity = Guid.NewGuid();
        var first = await SignInDeviceAsync(server, identity);
        var second = await SignInDeviceAsync(server, identity);
        var agent = await SignInDeviceAsync(server, identity);
        var removed = await SignInDeviceAsync(server, identity);
        var personal = Guid.NewGuid();
        var project = Guid.NewGuid();
        var created = await SendAsync(server, HttpMethod.Post, "/api/vault", first.Access.Token, new
        {
            passphraseEnvelope = Envelope(),
            recoveryEnvelope = Envelope(),
            contentKeys = new[] { Key(personal, "Personal"), Key(project, "Project") }
        });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var agentToken = await AgentTokenAsync(server, agent);
        await ItemRequests.GrantAsync(server, agent.DeviceId, project);

        if (removeAgentInstead)
        {
            var otherAgent = await SignInDeviceAsync(server, identity);
            var otherAgentToken = await AgentTokenAsync(server, otherAgent);
            await ItemRequests.GrantAsync(server, otherAgent.DeviceId, project);
            Assert.Equal(HttpStatusCode.OK,
                (await SendAsync(server, HttpMethod.Delete, $"/api/devices/{otherAgent.DeviceId}", first.Access.Token))
                .Status);

            return new Vault(first, second, agent, agentToken, otherAgent, otherAgentToken, personal, project);
        }

        var removal = await SendAsync(server, HttpMethod.Delete, $"/api/devices/{removed.DeviceId}", first.Access.Token);
        Assert.Equal(HttpStatusCode.OK, removal.Status);

        return new Vault(first, second, agent, agentToken, removed, removed.Access.Token, personal, project);
    }

    private sealed record Vault(SignedInDevice First, SignedInDevice Second, SignedInDevice Agent, string AgentToken,
        SignedInDevice Removed, string RemovedToken, Guid Personal, Guid Project);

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

    private static object Replacement(Vault vault, Guid personalSuccessor, Guid projectSuccessor, int version = 1) => new
    {
        vaultKeyVersion = version,
        passphraseEnvelope = Envelope(),
        recoveryEnvelope = Envelope(),
        contentKeys = new[]
        {
            Key(vault.Personal, "Personal"), Key(vault.Project, "Project"),
            Key(personalSuccessor, "Personal", vault.Personal), Key(projectSuccessor, "Project", vault.Project)
        },
        sealedKeys = new[]
        {
            Seal(vault.First.DeviceId, null), Seal(vault.Second.DeviceId, null),
            Seal(vault.Agent.DeviceId, projectSuccessor)
        }
    };

    private static Task<Answer> ClaimAsync(WebApiHost<Program> server, string token) =>
        SendAsync(server, HttpMethod.Put, "/api/keys/replacement-claim", token);

    private static async Task<long> UploadAsync(WebApiHost<Program> server, string token, Guid itemId, Guid keyId,
        long? baseRevision = null)
    {
        var upload = await ItemRequests.UploadAsync(server, token, itemId, [1, 2, 3], keyId, baseRevision);
        Assert.Equal(HttpStatusCode.OK, upload.Status);

        return upload.Data.GetProperty("revision").GetInt64();
    }

    [FunctionalFact]
    public async Task GivenAFullDeviceRemoved_WhenAnotherReplacesTheKeys_ThenEveryRemainingDeviceReadsTheNewOnesAndTheOldAreRetired()
    {
        // Arrange: an item encrypted with each key, before the removal.
        var server = Start();
        var vault = await VaultAsync(server);
        var note = Guid.NewGuid();
        var task = Guid.NewGuid();
        var noteRevision = await UploadAsync(server, vault.First.Access.Token, note, vault.Personal);
        var taskRevision = await UploadAsync(server, vault.First.Access.Token, task, vault.Project);
        var due = (await SendAsync(server, HttpMethod.Get, "/api/devices", vault.Second.Access.Token)).Data
            .GetProperty("keyReplacement");
        Assert.True(due.GetProperty("vaultKey").GetBoolean());
        Assert.Equal(2, due.GetProperty("contentKeyIds").GetArrayLength());
        var personalSuccessor = Guid.NewGuid();
        var projectSuccessor = Guid.NewGuid();

        // Act: the first claims and replaces; the second, finding it claimed, waits.
        var claimed = await ClaimAsync(server, vault.First.Access.Token);
        var refused = await ClaimAsync(server, vault.Second.Access.Token);
        var listed = (await SendAsync(server, HttpMethod.Get, "/api/devices", vault.Second.Access.Token)).Data
            .GetProperty("keyReplacement");
        var replaced = await SendAsync(server, HttpMethod.Put, "/api/vault/envelopes", vault.First.Access.Token,
            Replacement(vault, personalSuccessor, projectSuccessor));

        // Assert: one device holds the claim, and every device sees which.
        Assert.Equal(HttpStatusCode.OK, claimed.Status);
        Assert.Equal(HttpStatusCode.Conflict, refused.Status);
        Assert.Equal([VaultMessages.KeyReplacementHeldElsewhere], refused.Errors);
        Assert.Equal(vault.First.DeviceId, refused.Data.GetProperty("deviceId").GetGuid());
        Assert.Equal(vault.First.DeviceId, listed.GetProperty("claim").GetProperty("deviceId").GetGuid());
        Assert.Equal(HttpStatusCode.OK, replaced.Status);
        Assert.Equal(2, replaced.Data.GetProperty("vaultKeyVersion").GetInt32());
        Assert.Contains(2, _live.KeysChanged);

        // The other full device reads the new version, the successors and the new vault key sealed to it.
        var envelopes = await SendAsync(server, HttpMethod.Get, "/api/vault", vault.Second.Access.Token);
        Assert.Equal(2, envelopes.Data.GetProperty("vaultKeyVersion").GetInt32());
        var keys = (await SendAsync(server, HttpMethod.Get, "/api/keys", vault.Second.Access.Token)).Data;
        Assert.Equal(2, keys.GetProperty("vaultKeyVersion").GetInt32());
        Assert.Equal(vault.Project.ToString(), keys.GetProperty("contentKeys").EnumerateArray()
            .Single(x => x.GetProperty("id").GetGuid() == projectSuccessor).GetProperty("replaces").GetString());
        Assert.Single(keys.GetProperty("sealedKeys").EnumerateArray(), x => x.GetProperty("kind").GetString() == "VaultKey");

        // The agent reads the project's successor, sealed to it, naming the key it replaces.
        var agentKeys = (await SendAsync(server, HttpMethod.Get, "/api/keys", vault.AgentToken)).Data;
        var sealedSuccessor = Assert.Single(agentKeys.GetProperty("sealedKeys").EnumerateArray(),
            x => x.GetProperty("contentKeyId").GetGuid() == projectSuccessor);
        Assert.Equal(vault.Project, sealedSuccessor.GetProperty("replaces").GetGuid());

        // An upload with a replaced key is refused; the device re-encrypts with the successor.
        var stale = await ItemRequests.UploadAsync(server, vault.Second.Access.Token, note, [4], vault.Personal,
            noteRevision);
        Assert.Equal(HttpStatusCode.BadRequest, stale.Status);
        Assert.Equal([ItemMessages.ContentKeyUnknown], stale.Errors);

        // A key still used is not retired; once its items are re-encrypted, it is.
        var inUse = await SendAsync(server, HttpMethod.Delete, $"/api/keys/{vault.Personal}", vault.First.Access.Token);
        Assert.Equal(HttpStatusCode.Conflict, inUse.Status);
        Assert.Equal([VaultMessages.ContentKeyInUse], inUse.Errors);
        await UploadAsync(server, vault.First.Access.Token, note, personalSuccessor, noteRevision);
        await UploadAsync(server, vault.First.Access.Token, task, projectSuccessor, taskRevision);
        var retired = await SendAsync(server, HttpMethod.Delete, $"/api/keys/{vault.Personal}", vault.First.Access.Token);
        var retiredProject = await SendAsync(server, HttpMethod.Delete, $"/api/keys/{vault.Project}", vault.First.Access.Token);
        Assert.Equal(HttpStatusCode.OK, retired.Status);
        Assert.Equal(HttpStatusCode.OK, retiredProject.Status);
        var released = await SendAsync(server, HttpMethod.Delete, "/api/keys/replacement-claim", vault.First.Access.Token);
        Assert.Equal(HttpStatusCode.OK, released.Status);

        // Nothing is due any more; the retired keys are gone from every list, their bytes erased.
        var after = (await SendAsync(server, HttpMethod.Get, "/api/devices", vault.Second.Access.Token)).Data
            .GetProperty("keyReplacement");
        Assert.False(after.GetProperty("due").GetBoolean());
        Assert.Equal(0, after.GetProperty("retiringKeyIds").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("claim").ValueKind);
        var kept = (await SendAsync(server, HttpMethod.Get, "/api/keys", vault.Second.Access.Token)).Data
            .GetProperty("contentKeys").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(new[] { personalSuccessor, projectSuccessor }.Order(), kept.Order());
        Assert.DoesNotContain((await SendAsync(server, HttpMethod.Get, "/api/keys", vault.AgentToken)).Data
            .GetProperty("sealedKeys").EnumerateArray(), x => x.GetProperty("contentKeyId").GetGuid() == vault.Project);
        var erased = await QueryDatabaseAsync(server, database => database.ContentKeys
            .Where(x => x.PublicId == vault.Personal || x.PublicId == vault.Project).ToListAsync(Token));
        Assert.All(erased, x => Assert.Empty(x.WrappedKey));
        Assert.All(_logs.Entries, entry => Assert.DoesNotContain("wrappedKey", entry.ToString()));
    }

    [FunctionalFact]
    public async Task GivenTwoReplacementsOverOneVersion_WhenBothAreSentAtOnce_ThenOneIsStoredAndTheOtherFindsTheVersionChanged()
    {
        // Arrange
        var server = Start();
        var vault = await VaultAsync(server);
        await ClaimAsync(server, vault.First.Access.Token);

        // Act
        var answers = await Task.WhenAll(
            SendAsync(server, HttpMethod.Put, "/api/vault/envelopes", vault.First.Access.Token,
                Replacement(vault, Guid.NewGuid(), Guid.NewGuid())),
            SendAsync(server, HttpMethod.Put, "/api/vault/envelopes", vault.First.Access.Token,
                Replacement(vault, Guid.NewGuid(), Guid.NewGuid())));

        // Assert
        Assert.Single(answers, x => x.Status == HttpStatusCode.OK);
        Assert.Single(answers, x => x.Status == HttpStatusCode.Conflict);
        Assert.Equal(4, await QueryDatabaseAsync(server, database => database.ContentKeys
            .CountAsync(x => x.Account.PublicId == vault.First.AccountId, Token)));
    }

    [FunctionalFact]
    public async Task GivenAClaimLeftToExpire_WhenAnotherFullDeviceClaimsIt_ThenItTakesItOverAndTheFirstMayNotReplace()
    {
        // Arrange: the first device disappeared mid-replacement (AF-04).
        var server = Start();
        var vault = await VaultAsync(server);
        await ClaimAsync(server, vault.First.Access.Token);
        _clock.Advance(TimeSpan.FromMinutes(3));

        // Act
        var taken = await ClaimAsync(server, vault.Second.Access.Token);
        var late = await SendAsync(server, HttpMethod.Put, "/api/vault/envelopes", vault.First.Access.Token,
            Replacement(vault, Guid.NewGuid(), Guid.NewGuid()));

        // Assert
        Assert.Equal(HttpStatusCode.OK, taken.Status);
        Assert.Equal(vault.Second.DeviceId, taken.Data.GetProperty("deviceId").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, late.Status);
        Assert.Equal([VaultMessages.KeyReplacementNotClaimed], late.Errors);
    }

    [FunctionalFact]
    public async Task GivenAnAgentDeviceRemoved_WhenAFullDeviceReplacesItsProjectsKey_ThenTheSuccessorIsStoredAndSealedToTheOtherAgent()
    {
        // Arrange
        var server = Start();
        var vault = await VaultAsync(server, removeAgentInstead: true);
        var due = (await SendAsync(server, HttpMethod.Get, "/api/devices", vault.First.Access.Token)).Data
            .GetProperty("keyReplacement");
        Assert.False(due.GetProperty("vaultKey").GetBoolean());
        Assert.Equal(vault.Project, Assert.Single(due.GetProperty("contentKeyIds").EnumerateArray()).GetGuid());
        await ClaimAsync(server, vault.First.Access.Token);
        var successor = Guid.NewGuid();

        // Act
        var stored = await SendAsync(server, HttpMethod.Put, $"/api/keys/{successor}", vault.First.Access.Token,
            new { kind = "Project", wrappedKey = RandomBytes(73), replaces = vault.Project.ToString(), vaultKeyVersion = 1 });
        var toRemoved = await SendAsync(server, HttpMethod.Put, $"/api/devices/{vault.Removed.DeviceId}/keys",
            vault.First.Access.Token, new { keys = new[] { Seal(vault.Removed.DeviceId, successor) } });
        var sealedKeys = await SendAsync(server, HttpMethod.Put, $"/api/devices/{vault.Agent.DeviceId}/keys",
            vault.First.Access.Token, new { keys = new[] { Seal(vault.Agent.DeviceId, successor) } });
        var byAgent = await ClaimAsync(server, vault.AgentToken);
        var byRemoved = await ClaimAsync(server, vault.RemovedToken);

        // Assert
        Assert.Equal(HttpStatusCode.Created, stored.Status);
        Assert.Equal(HttpStatusCode.NotFound, toRemoved.Status);
        Assert.Equal(HttpStatusCode.OK, sealedKeys.Status);
        Assert.Equal(HttpStatusCode.Forbidden, byAgent.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, byRemoved.Status);
        var agentKeys = (await SendAsync(server, HttpMethod.Get, "/api/keys", vault.AgentToken)).Data;
        Assert.Contains(agentKeys.GetProperty("sealedKeys").EnumerateArray(),
            x => x.GetProperty("contentKeyId").GetGuid() == successor
                 && x.GetProperty("replaces").GetGuid() == vault.Project);
        var after = (await SendAsync(server, HttpMethod.Get, "/api/devices", vault.First.Access.Token)).Data
            .GetProperty("keyReplacement");
        Assert.False(after.GetProperty("due").GetBoolean());
        Assert.Equal(vault.Project, Assert.Single(after.GetProperty("retiringKeyIds").EnumerateArray()).GetGuid());
    }

    [FunctionalFact]
    public async Task GivenAnotherDeviceReplacingTheKeys_WhenAProjectsKeyIsMade_ThenItWaitsForTheReplacement()
    {
        // Arrange
        var server = Start();
        var vault = await VaultAsync(server);
        await ClaimAsync(server, vault.First.Access.Token);

        // Act
        var made = await SendAsync(server, HttpMethod.Put, $"/api/keys/{Guid.NewGuid()}", vault.Second.Access.Token,
            new { kind = "Project", wrappedKey = RandomBytes(73) });

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, made.Status);
        Assert.Equal([VaultMessages.KeyReplacementHeldElsewhere], made.Errors);
    }

    private sealed class RecordingLiveConnections : ILiveConnections
    {
        private readonly List<int> _keysChanged = [];

        public IReadOnlyList<int> KeysChanged
        {
            get
            {
                lock (_keysChanged)
                {
                    return [.. _keysChanged];
                }
            }
        }

        public Task CloseAccountAsync(Guid accountId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task PairingRequestedAsync(Guid deviceId, Guid pairingId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task SignOutDeviceAsync(Guid accountId, Guid deviceId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task ItemsChangedAsync(Guid accountId, Guid uploaderId, ItemChange change,
            IReadOnlyCollection<Guid> agentDeviceIds, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task VaultMovedAsync(Guid accountId, VaultMoveOutput move, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task SubscriptionChangedAsync(Guid accountId, SubscriptionView subscription,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public Task KeysChangedAsync(Guid accountId, int vaultKeyVersion, CancellationToken cancellationToken)
        {
            lock (_keysChanged)
            {
                _keysChanged.Add(vaultKeyVersion);
            }

            return Task.CompletedTask;
        }
    }
}
