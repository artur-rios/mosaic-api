using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.WebApi.Controllers;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-12, end to end on the server: a full device replaces its account's passphrase envelope through
///     <c>PUT /api/vault/passphrase-envelope</c>, naming the envelope it read by its wrapped key, and only that envelope
///     changes: the recovery envelope and the content keys stay byte for byte (FR-VK-11). An envelope replaced meanwhile
///     is a conflict, two devices racing included; an envelope that is not one Mosaic makes is refused; an agent device is
///     refused; an account without a vault has none to replace; changes are limited per account; nothing is logged.
/// </summary>
public class VaultControllerPassphraseTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string VaultRoute = "/api/vault";
    private const string PassphraseRoute = "/api/vault/passphrase-envelope";

    private readonly RecordingLoggerProvider _logs = new();

    private WebApiHost<Program> Start() => StartServer(options => options.LoggerProviders.Add(_logs));

    /// <summary>Random bytes stand for what the device wraps: the server cannot tell them from ciphertext.</summary>
    private static string RandomBytes(int length)
    {
        var bytes = new byte[length];
        Random.Shared.NextBytes(bytes);

        return Convert.ToBase64String(bytes);
    }

    private static Dictionary<string, object?> Envelope(int opsLimit = 3, long memLimit = 268435456L) => new()
    {
        ["wrappedKey"] = RandomBytes(73),
        ["salt"] = RandomBytes(16),
        ["opsLimit"] = opsLimit,
        ["memLimit"] = memLimit
    };

    private static Dictionary<string, object?> ContentKey(string kind = "Personal") => new()
    {
        ["id"] = Guid.NewGuid().ToString(),
        ["kind"] = kind,
        ["wrappedKey"] = RandomBytes(73)
    };

    private static Dictionary<string, object?> NewVault() => new()
    {
        ["passphraseEnvelope"] = Envelope(),
        ["recoveryEnvelope"] = Envelope(),
        ["contentKeys"] = new[] { ContentKey(), ContentKey("Project") }
    };

    private static Dictionary<string, object?> PassphraseOf(Dictionary<string, object?> vault) =>
        (Dictionary<string, object?>)vault["passphraseEnvelope"]!;

    private static Dictionary<string, object?> RecoveryOf(Dictionary<string, object?> vault) =>
        (Dictionary<string, object?>)vault["recoveryEnvelope"]!;

    private static string WrappedKeyOf(Dictionary<string, object?> envelope) => (string)envelope["wrappedKey"]!;

    /// <summary>The body of a change: the new envelope, and the wrapped key of the one it replaces.</summary>
    private static Dictionary<string, object?> Change(Dictionary<string, object?> envelope, string? replaced) => new()
    {
        ["passphraseEnvelope"] = envelope,
        ["replacedWrappedKey"] = replaced
    };

    private static async Task<Dictionary<string, object?>> CreateAsync(WebApiHost<Program> server, string accessToken)
    {
        var vault = NewVault();
        using var request = new HttpRequestMessage(HttpMethod.Post, VaultRoute);
        request.Content = JsonContent.Create(vault);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var response = await server.Client.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        return vault;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> SendAsync(
        WebApiHost<Program> server, HttpMethod method, string route, string? accessToken, object? body = null)
    {
        using var request = new HttpRequestMessage(method, route);

        if (body is not null)
        {
            request.Content = body is string text
                ? new StringContent(text, Encoding.UTF8, "application/json")
                : JsonContent.Create(body);
        }

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        var response = await server.Client.SendAsync(request, Token);
        var answer = await response.Content.ReadAsStringAsync(Token);

        return (response.StatusCode, answer.Length == 0 ? default : JsonDocument.Parse(answer).RootElement, response);
    }

    private static Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> ReplaceAsync(
        WebApiHost<Program> server, string? accessToken, object? body) =>
        SendAsync(server, HttpMethod.Put, PassphraseRoute, accessToken, body);

    private static List<string?> Errors(JsonElement body) =>
        [.. body.GetProperty("errors").EnumerateArray().Select(error => error.GetString())];

    /// <summary>What the server stores of the account's vault: its two envelopes and its content keys.</summary>
    private static async Task<(VaultEnvelope Passphrase, VaultEnvelope Recovery, List<ContentKey> Keys)> StoredAsync(
        WebApiHost<Program> server, Guid accountId) =>
        await QueryDatabaseAsync(server, async database =>
        {
            var id = await database.Accounts.Where(x => x.PublicId == accountId).Select(x => x.Id).SingleAsync(Token);
            var envelopes = await database.VaultEnvelopes.Where(x => x.AccountId == id).ToListAsync(Token);
            var keys = await database.ContentKeys.Where(x => x.AccountId == id).OrderBy(x => x.PublicId)
                .ToListAsync(Token);

            return (envelopes.Single(x => x.Kind == VaultEnvelopeKind.Passphrase),
                envelopes.Single(x => x.Kind == VaultEnvelopeKind.Recovery), keys);
        });

    private static void Holds(Dictionary<string, object?> sent, VaultEnvelope stored)
    {
        Assert.Equal(Convert.FromBase64String((string)sent["wrappedKey"]!), stored.WrappedKey);
        Assert.Equal(Convert.FromBase64String((string)sent["salt"]!), stored.Salt);
        Assert.Equal((int)sent["opsLimit"]!, stored.OpsLimit);
        Assert.Equal((long)sent["memLimit"]!, stored.MemLimit);
    }

    private static async Task VaultUnchangedAsync(WebApiHost<Program> server, Guid accountId,
        Dictionary<string, object?> vault)
    {
        var (passphrase, recovery, _) = await StoredAsync(server, accountId);
        Holds(PassphraseOf(vault), passphrase);
        Holds(RecoveryOf(vault), recovery);
    }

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

    private void NothingWasLogged(params string[] values)
    {
        Assert.All(_logs.Entries, entry => Assert.All(values, value =>
            Assert.False(entry.ToString().Contains(value, StringComparison.Ordinal),
                "A log entry holds what a passphrase change sent.")));
    }

    [FunctionalFact]
    public async Task GivenAVault_WhenAFullDeviceReplacesThePassphraseEnvelopeItRead_ThenOnlyThatEnvelopeChanges()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var creator = await SignInDeviceAsync(server, identity);
        var changing = await SignInDeviceAsync(server, identity);
        var vault = await CreateAsync(server, creator.Access.Token);
        var (_, recoveryBefore, keysBefore) = await StoredAsync(server, changing.AccountId);
        var envelope = Envelope(opsLimit: 4, memLimit: 134217728L);

        // Act
        var (status, body, response) = await ReplaceAsync(server, changing.Access.Token,
            Change(envelope, WrappedKeyOf(PassphraseOf(vault))));

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(VaultMessages.PassphraseEnvelopeReplaced, body.GetProperty("messages")[0].GetString());
        Assert.True(body.GetProperty("data").GetProperty("replaced").GetBoolean());
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());

        var (passphrase, recovery, keys) = await StoredAsync(server, changing.AccountId);
        Holds(envelope, passphrase);
        Assert.True(passphrase.UpdatedAt > recoveryBefore.UpdatedAt);
        Holds(RecoveryOf(vault), recovery);
        Assert.Equal(recoveryBefore.UpdatedAt, recovery.UpdatedAt);
        Assert.Equal(keysBefore.Select(x => (x.PublicId, x.Kind, x.WrappedKey, x.RetiredAt)),
            keys.Select(x => (x.PublicId, x.Kind, x.WrappedKey, x.RetiredAt)));

        // Every device of the account reads the new envelope, and the recovery envelope as it was.
        var (_, read, _) = await SendAsync(server, HttpMethod.Get, VaultRoute, creator.Access.Token);
        Assert.Equal(WrappedKeyOf(envelope),
            read.GetProperty("data").GetProperty("passphraseEnvelope").GetProperty("wrappedKey").GetString());
        Assert.Equal(WrappedKeyOf(RecoveryOf(vault)),
            read.GetProperty("data").GetProperty("recoveryEnvelope").GetProperty("wrappedKey").GetString());
        NothingWasLogged(WrappedKeyOf(envelope), (string)envelope["salt"]!, WrappedKeyOf(PassphraseOf(vault)),
            WrappedKeyOf(RecoveryOf(vault)));
    }

    [FunctionalFact]
    public async Task GivenAChangedPassphrase_WhenTheDeviceChangesItAgain_ThenItNamesTheEnvelopeItLastStored()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var vault = await CreateAsync(server, device.Access.Token);
        var first = Envelope();
        await ReplaceAsync(server, device.Access.Token, Change(first, WrappedKeyOf(PassphraseOf(vault))));
        var second = Envelope();

        // Act
        var stale = await ReplaceAsync(server, device.Access.Token, Change(second, WrappedKeyOf(PassphraseOf(vault))));
        var current = await ReplaceAsync(server, device.Access.Token, Change(second, WrappedKeyOf(first)));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, stale.Status);
        Assert.Equal(HttpStatusCode.OK, current.Status);
        Holds(second, (await StoredAsync(server, device.AccountId)).Passphrase);
    }

    [FunctionalFact]
    public async Task GivenTheEnvelopeWasReplacedSinceTheDeviceReadIt_WhenItReplacesIt_ThenItIsAConflictAndNothingChanges()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var vault = await CreateAsync(server, device.Access.Token);

        // Act
        var (status, body, _) = await ReplaceAsync(server, device.Access.Token, Change(Envelope(), RandomBytes(73)));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal([VaultMessages.PassphraseEnvelopeChanged], Errors(body));
        await VaultUnchangedAsync(server, device.AccountId, vault);
    }

    [FunctionalFact]
    public async Task GivenTwoDevicesThatReadTheSameEnvelope_WhenBothReplaceItAtOnce_ThenOneSucceedsAndTheOtherIsAConflict()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var devices = new[]
        {
            await SignInDeviceAsync(server, identity), await SignInDeviceAsync(server, identity),
            await SignInDeviceAsync(server, identity), await SignInDeviceAsync(server, identity)
        };
        var vault = await CreateAsync(server, devices[0].Access.Token);
        var read = WrappedKeyOf(PassphraseOf(vault));
        var envelopes = devices.Select(_ => Envelope()).ToList();

        // Act
        var answers = await Task.WhenAll(devices.Select((device, index) =>
            ReplaceAsync(server, device.Access.Token, Change(envelopes[index], read))));

        // Assert
        var won = Assert.Single(answers, answer => answer.Status == HttpStatusCode.OK);
        Assert.All(answers.Where(answer => answer.Status != HttpStatusCode.OK), answer =>
        {
            Assert.Equal(HttpStatusCode.Conflict, answer.Status);
            Assert.Equal([VaultMessages.PassphraseEnvelopeChanged], Errors(answer.Body));
        });
        var stored = (await StoredAsync(server, devices[0].AccountId)).Passphrase;
        Holds(envelopes[Array.IndexOf(answers, won)], stored);
    }

    [FunctionalFact]
    public async Task GivenTwoWritersThatReadTheSameEnvelope_WhenBothSaveIt_ThenTheSecondFailsOnTheWrappedKeyItRead()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await CreateAsync(server, device.Access.Token);
        await using var firstScope = server.Services.CreateAsyncScope();
        await using var secondScope = server.Services.CreateAsyncScope();
        var first = firstScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var second = secondScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var firstEnvelope = await first.VaultEnvelopes.SingleAsync(x =>
            x.Account.PublicId == device.AccountId && x.Kind == VaultEnvelopeKind.Passphrase, Token);
        var secondEnvelope = await second.VaultEnvelopes.SingleAsync(x =>
            x.Account.PublicId == device.AccountId && x.Kind == VaultEnvelopeKind.Passphrase, Token);
        firstEnvelope.WrappedKey = Convert.FromBase64String(RandomBytes(73));
        secondEnvelope.WrappedKey = Convert.FromBase64String(RandomBytes(73));
        await first.SaveChangesAsync(Token);

        // Act
        var save = () => second.SaveChangesAsync(Token);

        // Assert
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(save);
    }

    public static TheoryData<string, string> WrongBodies() => new()
    {
        { "no new envelope", "{\"replacedWrappedKey\":\"AQID\"}" },
        { "no replaced key", "{\"passphraseEnvelope\":{\"wrappedKey\":\"AQID\",\"salt\":\"AQIDBAUGBwgJCgsMDQ4PEA==\",\"opsLimit\":3,\"memLimit\":268435456}}" },
        { "a salt too short", "{\"passphraseEnvelope\":{\"wrappedKey\":\"AQID\",\"salt\":\"AQID\",\"opsLimit\":3,\"memLimit\":268435456},\"replacedWrappedKey\":\"AQID\"}" },
        { "no operations", "{\"passphraseEnvelope\":{\"wrappedKey\":\"AQID\",\"salt\":\"AQIDBAUGBwgJCgsMDQ4PEA==\",\"opsLimit\":0,\"memLimit\":268435456},\"replacedWrappedKey\":\"AQID\"}" },
        { "too little memory", "{\"passphraseEnvelope\":{\"wrappedKey\":\"AQID\",\"salt\":\"AQIDBAUGBwgJCgsMDQ4PEA==\",\"opsLimit\":3,\"memLimit\":1024},\"replacedWrappedKey\":\"AQID\"}" },
        { "a replaced key that is not base64", "{\"passphraseEnvelope\":{\"wrappedKey\":\"AQID\",\"salt\":\"AQIDBAUGBwgJCgsMDQ4PEA==\",\"opsLimit\":3,\"memLimit\":268435456},\"replacedWrappedKey\":\"not base64!\"}" }
    };

    [FunctionalTheory]
    [MemberData(nameof(WrongBodies))]
    public async Task GivenAChangeThatIsNotOneMosaicMakes_WhenSent_ThenItIsABadRequestAndNothingChanges(string _,
        string body)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var vault = await CreateAsync(server, device.Access.Token);

        // Act
        var (status, answer, _) = await ReplaceAsync(server, device.Access.Token, body);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Single(Errors(answer));
        await VaultUnchangedAsync(server, device.AccountId, vault);
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItReplacesThePassphraseEnvelope_ThenItIsRefusedAndNothingChanges()
    {
        // Arrange
        var server = Start();
        var identity = Guid.NewGuid();
        var creator = await SignInDeviceAsync(server, identity);
        var vault = await CreateAsync(server, creator.Access.Token);
        var agentToken = await AgentTokenAsync(server, await SignInDeviceAsync(server, identity));

        // Act
        var (status, body, _) = await ReplaceAsync(server, agentToken,
            Change(Envelope(), WrappedKeyOf(PassphraseOf(vault))));

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal([VaultMessages.AgentDeviceCannotChangePassphrase], Errors(body));
        await VaultUnchangedAsync(server, creator.AccountId, vault);
    }

    [FunctionalFact]
    public async Task GivenAnAccountWithoutAVault_WhenItsDeviceReplacesThePassphraseEnvelope_ThenThereIsNoneAndNoneIsMade()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, body, _) = await ReplaceAsync(server, device.Access.Token, Change(Envelope(), RandomBytes(73)));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal([VaultMessages.VaultNotFound], Errors(body));
        Assert.False(await QueryDatabaseAsync(server, database =>
            database.VaultEnvelopes.AnyAsync(x => x.Account.PublicId == device.AccountId, Token)));
    }

    [FunctionalFact]
    public async Task GivenAnotherAccountsVault_WhenThisAccountsDeviceNamesItsEnvelope_ThenItReachesOnlyItsOwnAccount()
    {
        // Arrange
        var server = Start();
        var other = await SignInDeviceAsync(server);
        var otherVault = await CreateAsync(server, other.Access.Token);
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, _, _) = await ReplaceAsync(server, device.Access.Token,
            Change(Envelope(), WrappedKeyOf(PassphraseOf(otherVault))));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
        await VaultUnchangedAsync(server, other.AccountId, otherVault);
    }

    [FunctionalFact]
    public async Task GivenAnAccountThatSpentItsBudget_WhenItsDeviceChangesThePassphraseAgain_ThenItIs429WithRetryAfter()
    {
        // Arrange
        Env.Set("MOSAIC_RATE_LIMIT_TARGET_PERMIT_LIMIT", "2");
        Env.Set("MOSAIC_RATE_LIMIT_TARGET_WINDOW_SECONDS", "300");
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var vault = await CreateAsync(server, device.Access.Token);
        await ReplaceAsync(server, device.Access.Token, Change(Envelope(), RandomBytes(73)));
        await ReplaceAsync(server, device.Access.Token, Change(Envelope(), RandomBytes(73)));

        // Act
        var (status, body, response) = await ReplaceAsync(server, device.Access.Token,
            Change(Envelope(), WrappedKeyOf(PassphraseOf(vault))));

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal([IdentityMessages.TooManyAttempts], Errors(body));
        Assert.Equal(TimeSpan.FromSeconds(300), response.Headers.RetryAfter!.Delta);
        await VaultUnchangedAsync(server, device.AccountId, vault);
    }

    [FunctionalFact]
    public async Task GivenNoAccessToken_WhenThePassphraseEnvelopeIsReplaced_ThenItIsUnauthorized()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, _, _) = await ReplaceAsync(server, null, Change(Envelope(), RandomBytes(73)));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [FunctionalFact]
    public async Task GivenABodyOverTheLimit_WhenThePassphraseEnvelopeIsReplaced_ThenItIsTooLarge()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        var body = Change(Envelope(), new string('A', VaultController.MaximumPassphraseBodyBytes));

        // Act
        var (status, _, _) = await ReplaceAsync(server, device.Access.Token, body);

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);
    }
}
