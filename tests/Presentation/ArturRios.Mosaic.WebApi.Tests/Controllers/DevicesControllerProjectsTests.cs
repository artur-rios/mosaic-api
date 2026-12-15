using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Moving;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Output;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-60, end to end on the server: a full device gives an agent device a project, sealing its key with no claim, and
///     the agent reads the project's items, older ones included, from the start of its feed; it takes a project away, the
///     key becoming due, the agent no longer receiving the project nor uploading to it, and a full device replaces the key
///     for the devices that keep it (UC-59). Neither races a replacement, and neither leaves a claim behind.
/// </summary>
public class DevicesControllerProjectsTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private readonly RecordingLoggerProvider _logs = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly RecordingLiveConnections _live = new();
    private bool _failGrantWrites;

    private WebApiHost<Program> Start() => StartServer(options =>
    {
        options.LoggerProviders.Add(_logs);
        options.TimeProvider = _clock;
        options.ConfigureServices = services =>
        {
            services.RemoveAll<ILiveConnections>();
            services.AddSingleton<ILiveConnections>(_live);
            services.AddScoped<IAsyncRepository<DeviceKeyGrant, long>>(provider =>
                new FailingGrantWrites(new EfRepository<DeviceKeyGrant, long>(provider.GetRequiredService<AppDbContext>()),
                    () => _failGrantWrites));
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

    private static Dictionary<string, object?> Key(Guid id, string kind) => new()
    {
        ["id"] = id.ToString(),
        ["kind"] = kind,
        ["wrappedKey"] = RandomBytes(73)
    };

    private static object Seals(params Guid?[] keys) => new
    {
        keys = keys.Select(key => new Dictionary<string, object?>
        {
            ["contentKeyId"] = key?.ToString(),
            ["sealedKey"] = RandomBytes(120)
        }).ToArray()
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
    ///     An account with a vault: a personal key and two projects' keys, two full devices, an agent device holding the
    ///     first project and another agent device holding both.
    /// </summary>
    private async Task<Vault> VaultAsync(WebApiHost<Program> server)
    {
        var identity = Guid.NewGuid();
        var first = await SignInDeviceAsync(server, identity);
        var second = await SignInDeviceAsync(server, identity);
        var agent = await SignInDeviceAsync(server, identity);
        var otherAgent = await SignInDeviceAsync(server, identity);
        var personal = Guid.NewGuid();
        var alpha = Guid.NewGuid();
        var beta = Guid.NewGuid();
        var created = await SendAsync(server, HttpMethod.Post, "/api/vault", first.Access.Token, new
        {
            passphraseEnvelope = Envelope(),
            recoveryEnvelope = Envelope(),
            contentKeys = new[] { Key(personal, "Personal"), Key(alpha, "Project"), Key(beta, "Project") }
        });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var agentToken = await AgentTokenAsync(server, agent);
        var otherAgentToken = await AgentTokenAsync(server, otherAgent);
        await ItemRequests.GrantAsync(server, agent.DeviceId, alpha);
        await ItemRequests.GrantAsync(server, otherAgent.DeviceId, alpha);
        await ItemRequests.GrantAsync(server, otherAgent.DeviceId, beta);

        return new Vault(first, second, agent, agentToken, otherAgent, otherAgentToken, personal, alpha, beta);
    }

    private sealed record Vault(SignedInDevice First, SignedInDevice Second, SignedInDevice Agent, string AgentToken,
        SignedInDevice OtherAgent, string OtherAgentToken, Guid Personal, Guid Alpha, Guid Beta);

    private static async Task<string> AgentTokenAsync(WebApiHost<Program> server, SignedInDevice device)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await database.Devices.SingleAsync(x => x.PublicId == device.DeviceId, Token);
        stored.Kind = DeviceKind.Agent;
        stored.Client = DeviceClient.Cli;
        await database.SaveChangesAsync(Token);

        return scope.ServiceProvider.GetRequiredService<IAccessTokenIssuer>()
            .Issue(new DeviceSessionIdentity(device.AccountId, device.DeviceId, DeviceKind.Agent)).Token;
    }

    private static async Task<long> UploadAsync(WebApiHost<Program> server, string token, Guid itemId, Guid keyId,
        long? baseRevision = null)
    {
        var upload = await ItemRequests.UploadAsync(server, token, itemId, [1, 2, 3], keyId, baseRevision);
        Assert.Equal(HttpStatusCode.OK, upload.Status);

        return upload.Data.GetProperty("revision").GetInt64();
    }

    private static async Task<List<Guid>> FeedAsync(WebApiHost<Program> server, string token, long since = 0)
    {
        var changes = await ItemRequests.ChangesAsync(server, token, since);
        Assert.Equal(HttpStatusCode.OK, changes.Status);

        return [.. changes.Data.GetProperty("changes").EnumerateArray().Select(x => x.GetProperty("id").GetGuid())];
    }

    private static async Task<List<Guid>> SealedToAsync(WebApiHost<Program> server, string token) =>
    [
        .. (await SendAsync(server, HttpMethod.Get, "/api/keys", token)).Data.GetProperty("sealedKeys").EnumerateArray()
        .Select(x => x.GetProperty("contentKeyId").GetGuid())
    ];

    private static async Task<List<Guid>> ProjectsAsync(WebApiHost<Program> server, string token, Guid deviceId)
    {
        var devices = (await SendAsync(server, HttpMethod.Get, "/api/devices", token)).Data.GetProperty("devices");

        return
        [
            .. devices.EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == deviceId).GetProperty("projects")
                .EnumerateArray().Select(x => x.GetGuid())
        ];
    }

    private static Task<Answer> ClaimAsync(WebApiHost<Program> server, string token) =>
        SendAsync(server, HttpMethod.Put, "/api/keys/replacement-claim", token);

    private static Task<Answer> TakeAsync(WebApiHost<Program> server, string token, Guid deviceId, Guid keyId) =>
        SendAsync(server, HttpMethod.Delete, $"/api/devices/{deviceId}/keys/{keyId}", token);

    [FunctionalFact]
    public async Task GivenAProjectWithOlderItems_WhenAFullDeviceGivesItToAnAgentDevice_ThenTheAgentReadsThemFromTheStartOfItsFeed()
    {
        // Arrange: the agent synced its own project up to a revision newer than beta's items.
        var server = Start();
        var vault = await VaultAsync(server);
        var older = Guid.NewGuid();
        await UploadAsync(server, vault.First.Access.Token, older, vault.Beta);
        var own = Guid.NewGuid();
        var cursor = await UploadAsync(server, vault.First.Access.Token, own, vault.Alpha);
        Assert.Equal([own], await FeedAsync(server, vault.AgentToken));

        // Act: no claim is held, and none is needed.
        var given = await SendAsync(server, HttpMethod.Put, $"/api/devices/{vault.Agent.DeviceId}/keys",
            vault.First.Access.Token, Seals(vault.Beta));

        // Assert
        Assert.Equal(HttpStatusCode.OK, given.Status);
        Assert.Equal(1, given.Data.GetProperty("sealed").GetInt32());
        Assert.Equal([DeviceMessages.ProjectsAdded], given.Body.GetProperty("messages").EnumerateArray()
            .Select(x => x.GetString()).ToList());
        Assert.Contains(vault.Beta, await SealedToAsync(server, vault.AgentToken));
        Assert.Equal(new[] { vault.Alpha, vault.Beta }.Order(), (await ProjectsAsync(server, vault.First.Access.Token,
            vault.Agent.DeviceId)).Order());
        Assert.Single(_live.KeysChanged);
        // The item older than its cursor is not in the feed from it: the agent reads its feed from the start again.
        Assert.Empty(await FeedAsync(server, vault.AgentToken, cursor));
        Assert.Equal([older, own], await FeedAsync(server, vault.AgentToken));
        Assert.Equal(HttpStatusCode.OK, (await ItemRequests.DownloadAsync(server, vault.AgentToken, older)).Status);
        // No claim is left behind: another full device may replace the keys at once.
        Assert.Equal(HttpStatusCode.OK, (await ClaimAsync(server, vault.Second.Access.Token)).Status);
    }

    [FunctionalTheory]
    [InlineData("personal", HttpStatusCode.BadRequest)]
    [InlineData("full-device", HttpStatusCode.BadRequest)]
    [InlineData("unknown-device", HttpStatusCode.NotFound)]
    [InlineData("removed-device", HttpStatusCode.NotFound)]
    [InlineData("agent-caller", HttpStatusCode.Forbidden)]
    [InlineData("held-elsewhere", HttpStatusCode.Conflict)]
    public async Task GivenAProjectThatMayNotBeGiven_WhenItIsGiven_ThenItIsRefusedAndTheAgentHoldsNothingMore(
        string which, HttpStatusCode status)
    {
        // Arrange
        var server = Start();
        var vault = await VaultAsync(server);
        var target = which switch
        {
            "full-device" => vault.Second.DeviceId,
            "unknown-device" => Guid.NewGuid(),
            _ => vault.Agent.DeviceId
        };

        if (which == "removed-device")
        {
            Assert.Equal(HttpStatusCode.OK,
                (await SendAsync(server, HttpMethod.Delete, $"/api/devices/{vault.Agent.DeviceId}", vault.First.Access.Token))
                .Status);
        }

        if (which == "held-elsewhere")
        {
            Assert.Equal(HttpStatusCode.OK, (await ClaimAsync(server, vault.Second.Access.Token)).Status);
        }

        var token = which == "agent-caller" ? vault.OtherAgentToken : vault.First.Access.Token;

        // Act
        var given = await SendAsync(server, HttpMethod.Put, $"/api/devices/{target}/keys", token,
            Seals(which == "personal" ? vault.Personal : vault.Beta));

        // Assert
        Assert.Equal(status, given.Status);
        if (which != "removed-device")
        {
            // A removed device's session has ended: it reads nothing more at all.
            Assert.DoesNotContain(vault.Beta, await SealedToAsync(server, vault.AgentToken));
        }
    }

    [FunctionalFact]
    public async Task GivenAnAgentDeviceWithTwoProjects_WhenAFullDeviceTakesOne_ThenItNoLongerReceivesNorUploadsItAndItsKeyIsDue()
    {
        // Arrange
        var server = Start();
        var vault = await VaultAsync(server);
        var task = Guid.NewGuid();
        var revision = await UploadAsync(server, vault.First.Access.Token, task, vault.Beta);
        var kept = Guid.NewGuid();
        await UploadAsync(server, vault.First.Access.Token, kept, vault.Alpha);
        Assert.Contains(task, await FeedAsync(server, vault.OtherAgentToken));

        // Act
        var taken = await TakeAsync(server, vault.First.Access.Token, vault.OtherAgent.DeviceId, vault.Beta);

        // Assert: the key is due, and the device holds alpha alone.
        Assert.Equal(HttpStatusCode.OK, taken.Status);
        Assert.Equal(vault.OtherAgent.DeviceId, taken.Data.GetProperty("deviceId").GetGuid());
        Assert.Equal(vault.Beta, taken.Data.GetProperty("keyId").GetGuid());
        Assert.True(taken.Data.GetProperty("removed").GetBoolean());
        var due = taken.Data.GetProperty("keyReplacement");
        Assert.False(due.GetProperty("vaultKey").GetBoolean());
        Assert.Equal([vault.Beta], due.GetProperty("contentKeyIds").EnumerateArray().Select(x => x.GetGuid()).ToList());
        Assert.Single(_live.KeysChanged);
        Assert.Equal([vault.Alpha], await SealedToAsync(server, vault.OtherAgentToken));
        Assert.Equal([vault.Alpha], await ProjectsAsync(server, vault.First.Access.Token, vault.OtherAgent.DeviceId));
        Assert.Equal([kept], await FeedAsync(server, vault.OtherAgentToken));
        Assert.Equal(HttpStatusCode.Forbidden, (await ItemRequests.DownloadAsync(server, vault.OtherAgentToken, task)).Status);
        var upload = await ItemRequests.UploadAsync(server, vault.OtherAgentToken, task, [9], vault.Beta, revision);
        Assert.Equal(HttpStatusCode.Forbidden, upload.Status);
        var listed = (await SendAsync(server, HttpMethod.Get, "/api/devices", vault.Second.Access.Token)).Data
            .GetProperty("keyReplacement");
        Assert.Equal([vault.Beta], listed.GetProperty("contentKeyIds").EnumerateArray().Select(x => x.GetGuid()).ToList());
        Assert.Equal(HttpStatusCode.OK, (await ClaimAsync(server, vault.Second.Access.Token)).Status);
    }

    [FunctionalFact]
    public async Task GivenAProjectTakenFromOneAgent_WhenAFullDeviceReplacesItsKey_ThenOnlyTheDeviceThatKeepsItHoldsTheSuccessor()
    {
        // Arrange: alpha is the agent's and the other agent's; it is taken from the other agent.
        var server = Start();
        var vault = await VaultAsync(server);
        var task = Guid.NewGuid();
        var revision = await UploadAsync(server, vault.First.Access.Token, task, vault.Alpha);
        Assert.Equal(HttpStatusCode.OK,
            (await TakeAsync(server, vault.First.Access.Token, vault.OtherAgent.DeviceId, vault.Alpha)).Status);
        Assert.Equal(HttpStatusCode.OK, (await ClaimAsync(server, vault.First.Access.Token)).Status);
        var successor = Guid.NewGuid();

        // Act: UC-59's steps for a project key due, sealing the successor to the device that keeps the project.
        var stored = await SendAsync(server, HttpMethod.Put, $"/api/keys/{successor}", vault.First.Access.Token,
            new { kind = "Project", wrappedKey = RandomBytes(73), replaces = vault.Alpha.ToString(), vaultKeyVersion = 1 });
        var sealedKeys = await SendAsync(server, HttpMethod.Put, $"/api/devices/{vault.Agent.DeviceId}/keys",
            vault.First.Access.Token, Seals(successor));
        await UploadAsync(server, vault.First.Access.Token, task, successor, revision);
        var retired = await SendAsync(server, HttpMethod.Delete, $"/api/keys/{vault.Alpha}", vault.First.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.Created, stored.Status);
        Assert.Equal(HttpStatusCode.OK, sealedKeys.Status);
        Assert.Equal(HttpStatusCode.OK, retired.Status);
        Assert.Equal([successor], await SealedToAsync(server, vault.AgentToken));
        Assert.Equal([task], await FeedAsync(server, vault.AgentToken));
        Assert.Equal([vault.Beta], await SealedToAsync(server, vault.OtherAgentToken));
        Assert.Empty(await FeedAsync(server, vault.OtherAgentToken));
    }

    [FunctionalTheory]
    [InlineData("last-project", HttpStatusCode.Conflict)]
    [InlineData("full-device", HttpStatusCode.BadRequest)]
    [InlineData("unknown-key", HttpStatusCode.NotFound)]
    [InlineData("unknown-device", HttpStatusCode.NotFound)]
    [InlineData("agent-caller", HttpStatusCode.Forbidden)]
    [InlineData("held-elsewhere", HttpStatusCode.Conflict)]
    public async Task GivenAProjectThatMayNotBeTaken_WhenItIsTaken_ThenItIsRefusedAndNothingChanges(string which,
        HttpStatusCode status)
    {
        // Arrange
        var server = Start();
        var vault = await VaultAsync(server);

        if (which == "held-elsewhere")
        {
            Assert.Equal(HttpStatusCode.OK, (await ClaimAsync(server, vault.Second.Access.Token)).Status);
        }

        var device = which switch
        {
            "last-project" => vault.Agent.DeviceId,
            "full-device" => vault.Second.DeviceId,
            "unknown-device" => Guid.NewGuid(),
            _ => vault.OtherAgent.DeviceId
        };
        var token = which == "agent-caller" ? vault.AgentToken : vault.First.Access.Token;

        // Act
        var taken = await TakeAsync(server, token, device, which == "unknown-key" ? Guid.NewGuid() : vault.Alpha);

        // Assert
        Assert.Equal(status, taken.Status);
        if (which == "last-project")
        {
            Assert.Equal([DeviceMessages.AgentLastProject], taken.Errors);
        }

        Assert.Equal([vault.Alpha], await SealedToAsync(server, vault.AgentToken));
        Assert.Equal(new[] { vault.Alpha, vault.Beta }.Order(), (await SealedToAsync(server, vault.OtherAgentToken)).Order());
        Assert.Empty(_live.KeysChanged);
    }

    [FunctionalFact]
    public async Task GivenAProjectTakenAlready_WhenItIsTakenAgain_ThenItAnswersThatNothingChanged()
    {
        // Arrange
        var server = Start();
        var vault = await VaultAsync(server);
        await TakeAsync(server, vault.First.Access.Token, vault.OtherAgent.DeviceId, vault.Beta);

        // Act
        var again = await TakeAsync(server, vault.First.Access.Token, vault.OtherAgent.DeviceId, vault.Beta);

        // Assert
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.False(again.Data.GetProperty("removed").GetBoolean());
        Assert.Single(_live.KeysChanged);
    }

    [FunctionalTheory]
    [InlineData("give")]
    [InlineData("take")]
    public async Task GivenTheChangeFailingPartway_WhenItRollsBack_ThenNothingChangedAndAnotherDeviceMayClaim(string which)
    {
        // Arrange
        var server = Start();
        var vault = await VaultAsync(server);
        _failGrantWrites = true;

        // Act
        var answer = which == "give"
            ? await SendAsync(server, HttpMethod.Put, $"/api/devices/{vault.Agent.DeviceId}/keys",
                vault.First.Access.Token, Seals(vault.Beta))
            : await TakeAsync(server, vault.First.Access.Token, vault.OtherAgent.DeviceId, vault.Beta);

        // Assert
        _failGrantWrites = false;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.Status);
        Assert.Equal([vault.Alpha], await SealedToAsync(server, vault.AgentToken));
        Assert.Equal(new[] { vault.Alpha, vault.Beta }.Order(), (await SealedToAsync(server, vault.OtherAgentToken)).Order());
        Assert.Equal(HttpStatusCode.OK, (await ClaimAsync(server, vault.Second.Access.Token)).Status);
    }

    [FunctionalFact]
    public async Task GivenItsOwnClaim_WhenAChangeOfTheClaimHolderFails_ThenItStillHoldsTheClaim()
    {
        // Arrange
        var server = Start();
        var vault = await VaultAsync(server);
        Assert.Equal(HttpStatusCode.OK, (await ClaimAsync(server, vault.First.Access.Token)).Status);
        _failGrantWrites = true;

        // Act
        var answer = await TakeAsync(server, vault.First.Access.Token, vault.OtherAgent.DeviceId, vault.Beta);

        // Assert
        _failGrantWrites = false;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.Status);
        var other = await ClaimAsync(server, vault.Second.Access.Token);
        Assert.Equal(HttpStatusCode.Conflict, other.Status);
        Assert.Equal(vault.First.DeviceId, other.Data.GetProperty("deviceId").GetGuid());
    }

    [FunctionalFact]
    public async Task GivenProjectsGivenAndTakenAtOnceWithClaims_WhenTheyRace_ThenNoChangeIsSavedWhileAnotherDeviceHoldsIt()
    {
        // Arrange
        var server = Start();
        var vault = await VaultAsync(server);

        // Act: a claim and a change sent together, many times; whichever wins, the other waits or is refused.
        for (var round = 0; round < 10; round++)
        {
            var claim = ClaimAsync(server, vault.Second.Access.Token);
            var given = SendAsync(server, HttpMethod.Put, $"/api/devices/{vault.Agent.DeviceId}/keys",
                vault.First.Access.Token, Seals(vault.Beta));
            var (claimed, change) = (await claim, await given);

            // Assert
            Assert.Equal(HttpStatusCode.OK, claimed.Status);
            Assert.Contains(change.Status, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            Assert.Equal(HttpStatusCode.OK,
                (await SendAsync(server, HttpMethod.Delete, "/api/keys/replacement-claim", vault.Second.Access.Token))
                .Status);
        }
    }

    /// <summary>The grants' repository, with its writes refused while <c>failing</c> says so.</summary>
    private sealed class FailingGrantWrites(EfRepository<DeviceKeyGrant, long> inner, Func<bool> failing)
        : IAsyncRepository<DeviceKeyGrant, long>
    {
        private const string Down = "The database is down.";

        public IQueryable<DeviceKeyGrant> Query() => inner.Query();

        public Task<DataOutput<IEnumerable<DeviceKeyGrant>>> GetAllAsync(CancellationToken ct = default) =>
            inner.GetAllAsync(ct);

        public Task<DataOutput<DeviceKeyGrant?>> GetByIdAsync(long id, CancellationToken ct = default) =>
            inner.GetByIdAsync(id, ct);

        public Task<DataOutput<long>> CreateAsync(DeviceKeyGrant entity, CancellationToken ct = default) =>
            failing() ? Task.FromResult(DataOutput<long>.New.WithError(Down)) : inner.CreateAsync(entity, ct);

        public Task<DataOutput<IEnumerable<long>>> CreateRangeAsync(IEnumerable<DeviceKeyGrant> entities,
            CancellationToken ct = default) =>
            failing()
                ? Task.FromResult(DataOutput<IEnumerable<long>>.New.WithError(Down))
                : inner.CreateRangeAsync(entities, ct);

        public Task<DataOutput<DeviceKeyGrant>> UpdateAsync(DeviceKeyGrant entity, CancellationToken ct = default) =>
            inner.UpdateAsync(entity, ct);

        public Task<DataOutput<IEnumerable<DeviceKeyGrant>>> UpdateRangeAsync(IEnumerable<DeviceKeyGrant> entities,
            CancellationToken ct = default) => inner.UpdateRangeAsync(entities, ct);

        public Task<DataOutput<long>> DeleteAsync(DeviceKeyGrant entity, CancellationToken ct = default) =>
            failing() ? Task.FromResult(DataOutput<long>.New.WithError(Down)) : inner.DeleteAsync(entity, ct);

        public Task<DataOutput<IEnumerable<long>>> DeleteRangeAsync(IEnumerable<long> ids, CancellationToken ct = default) =>
            failing()
                ? Task.FromResult(DataOutput<IEnumerable<long>>.New.WithError(Down))
                : inner.DeleteRangeAsync(ids, ct);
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
