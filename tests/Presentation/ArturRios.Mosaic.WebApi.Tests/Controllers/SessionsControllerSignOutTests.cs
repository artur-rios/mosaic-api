using System.Collections.Concurrent;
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
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-06, end to end on the server: a device signed in on the real database signs out through
///     <c>DELETE /api/sessions/current</c> (FR-AC-13). Its access token and its renewal token stop working at once, on a
///     protected path (the sync hub's negotiation) and at renewal. The relay of a Google sign-out to Heimdall is played
///     by <see cref="RecordingGoogleSignOut" />.
/// </summary>
public class SessionsControllerSignOutTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string SignOutRoute = "/api/sessions/current";
    private const string RenewRoute = "/api/sessions/renew";
    private const string ProtectedRoute = "/hubs/sync/negotiate?negotiateVersion=1";

    private readonly RecordingLoggerProvider _logs = new();
    private readonly RecordingGoogleSignOut _googleSignOut = new();

    private WebApiHost<Program> Start() => StartServer(options =>
    {
        options.LoggerProviders.Add(_logs);
        options.ConfigureServices = services =>
        {
            services.RemoveAll<IGoogleSignOutRelay>();
            services.AddSingleton<IGoogleSignOutRelay>(_googleSignOut);
        };
    });

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SignOutAsync(WebApiHost<Program> server,
        string? accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, SignOutRoute);

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        var response = await server.Client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);

        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private static async Task<HttpStatusCode> CallProtectedAsync(WebApiHost<Program> server, string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ProtectedRoute);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        return (await server.Client.SendAsync(request, Token)).StatusCode;
    }

    private static async Task<HttpStatusCode> RenewAsync(WebApiHost<Program> server, string renewalToken) =>
        (await server.Client.PostAsJsonAsync(RenewRoute, new { renewalToken }, Token)).StatusCode;

    private static Task<DeviceSession> SessionOfAsync(WebApiHost<Program> server, SignedInDevice device) =>
        QueryDatabaseAsync(server, database => database.DeviceSessions.AsNoTracking()
            .SingleAsync(x => x.Device.PublicId == device.DeviceId, Token));

    private void NothingSecretWasLogged(params string[] secrets)
    {
        foreach (var entry in _logs.Entries)
        {
            foreach (var secret in secrets)
            {
                Assert.DoesNotContain(secret, entry.ToString());
            }
        }
    }

    [FunctionalFact]
    public async Task GivenASignedInDevice_WhenItSignsOut_ThenItsSessionEndsAndItsTokensStopWorkingAtOnce()
    {
        // Arrange
        var server = Start();
        var identityId = Guid.NewGuid();
        var device = await SignInDeviceAsync(server, identityId);
        Assert.Equal(HttpStatusCode.OK, await CallProtectedAsync(server, device.Access.Token));

        // Act
        var (status, body) = await SignOutAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(IdentityMessages.SignedOut, body.GetProperty("messages")[0].GetString());
        Assert.NotNull((await SessionOfAsync(server, device)).EndedAt);
        // The access token has not expired, yet it no longer works (FR-AC-12); nor does the renewal token.
        Assert.Equal(HttpStatusCode.Unauthorized, await CallProtectedAsync(server, device.Access.Token));
        Assert.Equal(HttpStatusCode.Unauthorized, await RenewAsync(server, device.Renewal.Token));
        Assert.Equal([identityId], _googleSignOut.Relayed);
        NothingSecretWasLogged(device.Access.Token, device.Renewal.Token, identityId.ToString());
    }

    [FunctionalFact]
    public async Task GivenADeviceThatSignedOut_WhenItSignsOutAgain_ThenItIs401AndItsSessionStaysEndedAsItWas()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        Assert.Equal(HttpStatusCode.OK, (await SignOutAsync(server, device.Access.Token)).Status);
        var endedAt = (await SessionOfAsync(server, device)).EndedAt;

        // Act
        var (status, _) = await SignOutAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal(endedAt, (await SessionOfAsync(server, device)).EndedAt);
        Assert.Single(_googleSignOut.Relayed);
    }

    [FunctionalTheory]
    [InlineData(null)]
    [InlineData("not-a-token")]
    public async Task GivenNoValidAccessToken_WhenADeviceSignsOut_ThenItIs401AndNoSessionEnds(string? accessToken)
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, _) = await SignOutAsync(server, accessToken);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Null((await SessionOfAsync(server, device)).EndedAt);
        Assert.Empty(_googleSignOut.Relayed);
    }

    [FunctionalFact]
    public async Task GivenTwoDevicesOfOneAccount_WhenOneSignsOut_ThenTheOtherStaysSignedIn()
    {
        // Arrange
        var server = Start();
        var identityId = Guid.NewGuid();
        var signingOut = await SignInDeviceAsync(server, identityId);
        var other = await SignInDeviceAsync(server, identityId);
        Assert.Equal(signingOut.AccountId, other.AccountId);

        // Act
        var (status, _) = await SignOutAsync(server, signingOut.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Null((await SessionOfAsync(server, other)).EndedAt);
        Assert.Equal(HttpStatusCode.OK, await CallProtectedAsync(server, other.Access.Token));
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItSignsOut_ThenItsSessionEnds()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        string agentToken;

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await database.Devices.SingleAsync(x => x.PublicId == device.DeviceId, Token);
            stored.Kind = DeviceKind.Agent;
            await database.SaveChangesAsync(Token);
            agentToken = scope.ServiceProvider.GetRequiredService<IAccessTokenIssuer>()
                .Issue(new DeviceSessionIdentity(device.AccountId, device.DeviceId, DeviceKind.Agent)).Token;
        }

        // Act
        var (status, _) = await SignOutAsync(server, agentToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotNull((await SessionOfAsync(server, device)).EndedAt);
    }

    [FunctionalFact]
    public async Task GivenARenewalReadBeforeTheSignOut_WhenItIsSavedAfterIt_ThenItIsRefusedAndTheSessionStaysEnded()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);
        await using var scope = server.Services.CreateAsyncScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAsyncRepository<DeviceSession, long>>();
        var stale = await sessions.Query().Include(x => x.Device).ThenInclude(x => x.Account)
            .SingleAsync(x => x.Device.PublicId == device.DeviceId, Token);
        Assert.Equal(HttpStatusCode.OK, (await SignOutAsync(server, device.Access.Token)).Status);

        // Act
        stale.Renew(new RenewalGrant(RenewalTokens.HashOf("a-renewal-that-raced-the-sign-out-0123456789"),
            DateTimeOffset.UtcNow.AddDays(30)), DateTimeOffset.UtcNow);
        var saved = await sessions.UpdateAsync(stale, Token);

        // Assert
        Assert.False(saved.Success);
        Assert.Contains(RelationalErrors.ConcurrencyMessage, saved.Errors);
        Assert.NotNull((await SessionOfAsync(server, device)).EndedAt);
    }

    /// <summary>Records the identities whose sign-out was relayed, as the real relay would send them to Heimdall.</summary>
    private sealed class RecordingGoogleSignOut : IGoogleSignOutRelay
    {
        private readonly ConcurrentQueue<Guid> _relayed = new();

        public IReadOnlyList<Guid> Relayed => [.. _relayed];

        public Task RelayAsync(Guid identityId, CancellationToken cancellationToken)
        {
            _relayed.Enqueue(identityId);

            return Task.CompletedTask;
        }
    }
}
