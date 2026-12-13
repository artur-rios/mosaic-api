using System.Net;
using ArturRios.Jwt;
using ArturRios.Mosaic.WebApi.Hubs;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.WebApi.Tests.Hubs;

public class SyncHubTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string Negotiate = "/hubs/sync/negotiate?negotiateVersion=1";

    private static HubConnection Connect(WebApiHost<Program> server, string? token) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(server.Server.BaseAddress, SyncHub.Path), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult(token);
            })
            .Build();

    private static HttpRequestMessage NegotiateWith(string? bearer)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Negotiate);

        if (bearer is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        }

        return request;
    }

    [FunctionalFact]
    public async Task GivenNoToken_WhenTheHubIsNegotiated_ThenItIsRefused()
    {
        // Arrange
        var server = StartServer();

        // Act
        var response = await server.Client.SendAsync(NegotiateWith(null), Token);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenAValidAccessToken_WhenTheHubIsNegotiated_ThenItIsAccepted()
    {
        // Arrange
        var server = StartServer();

        // Act
        var response = await server.Client.SendAsync(NegotiateWith(await IssueTokenAsync(server)), Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenTheTokenInTheQueryStringAsABrowserSendsIt_WhenTheHubIsNegotiated_ThenItIsAccepted()
    {
        // Arrange
        var server = StartServer();

        // Act
        var response = await server.Client.PostAsync($"{Negotiate}&access_token={await IssueTokenAsync(server)}", null,
            Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenATokenInTheQueryStringOfAnotherPath_WhenRequested_ThenItIsNotTakenAsAToken()
    {
        // Arrange
        var server = StartServer();

        // Act
        var response = await server.Client.GetAsync($"/api/nothing-here?access_token={await IssueTokenAsync(server)}",
            Token);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenAnExpiredToken_WhenTheHubIsNegotiated_ThenItIsRefused()
    {
        // Arrange
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var server = StartServer(options => options.TimeProvider = clock);
        var token = await IssueTokenAsync(server);
        clock.Advance(TimeSpan.FromMinutes(16));

        // Act
        var response = await server.Client.SendAsync(NegotiateWith(token), Token);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenATokenSignedWithThePreviousKey_WhenTheHubIsNegotiated_ThenItIsAcceptedDuringTheRotation()
    {
        // Arrange
        var server = StartServer();
        var device = await SignInDeviceAsync(server);
        var token = new JwtHandler().CreateToken(new JwtConfiguration(900, FunctionalFixture.Issuer,
            FunctionalFixture.Audience, FunctionalFixture.PreviousSigningKey, new Dictionary<string, string>
            {
                ["sub"] = device.DeviceId.ToString(),
                ["account"] = device.AccountId.ToString(),
                ["device_kind"] = "Full",
                ["token_use"] = "access"
            }));

        // Act
        var response = await server.Client.SendAsync(NegotiateWith(token), Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [FunctionalFact]
    public async Task GivenAValidToken_WhenADeviceConnects_ThenItReceivesWhatIsSentToItsAccountAndDeviceGroups()
    {
        // Arrange
        var server = StartServer();
        var device = await SignInDeviceAsync(server);
        var accountId = device.AccountId;
        var deviceId = device.DeviceId;
        await using var connection = Connect(server, device.Access.Token);
        var received = new HashSet<string>();
        connection.On<string>("probe", message =>
        {
            lock (received)
            {
                received.Add(message);
            }
        });

        // Act: the hub joins the groups just after the handshake, so the probes are sent until they arrive.
        await connection.StartAsync(Token);
        var hub = server.Services.GetRequiredService<IHubContext<SyncHub>>();
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline && Count(received) < 2)
        {
            await hub.Clients.Group(SyncHub.AccountGroup(accountId)).SendAsync("probe", "account", Token);
            await hub.Clients.Group(SyncHub.DeviceGroup(deviceId)).SendAsync("probe", "device", Token);
            await Task.Delay(100, Token);
        }

        // Assert
        Assert.Equal(HubConnectionState.Connected, connection.State);
        Assert.Equal(["account", "device"], received.Order());
    }

    [FunctionalFact]
    public async Task GivenADeviceThatOpenedAPairing_WhenANewDeviceRequestsIt_ThenTheDeviceAloneIsToldPairingRequested()
    {
        // Arrange
        var server = StartServer();
        var identity = Guid.NewGuid();
        var creator = await SignInDeviceAsync(server, identity);
        var sibling = await SignInDeviceAsync(server, identity);
        var pairingId = Guid.NewGuid();
        await using var creatorConnection = Connect(server, creator.Access.Token);
        await using var siblingConnection = Connect(server, sibling.Access.Token);
        var received = new HashSet<string>();
        creatorConnection.On<System.Text.Json.JsonElement>(SyncHubLiveConnections.PairingRequested, message =>
        {
            lock (received)
            {
                received.Add($"creator:{message.GetProperty("pairingId").GetGuid()}");
            }
        });
        siblingConnection.On<System.Text.Json.JsonElement>(SyncHubLiveConnections.PairingRequested, _ =>
        {
            lock (received)
            {
                received.Add("sibling");
            }
        });

        // Act: the hub joins the groups just after the handshake, so the message is sent until it arrives.
        await creatorConnection.StartAsync(Token);
        await siblingConnection.StartAsync(Token);
        var live = server.Services.GetRequiredService<ArturRios.Mosaic.Shared.Sync.ILiveConnections>();
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline && Count(received) < 1)
        {
            await live.PairingRequestedAsync(creator.DeviceId, pairingId, Token);
            await Task.Delay(100, Token);
        }

        await Task.Delay(300, Token);

        // Assert
        Assert.Equal([$"creator:{pairingId}"], received);
    }

    private static int Count(HashSet<string> received)
    {
        lock (received)
        {
            return received.Count;
        }
    }

    [FunctionalFact]
    public async Task GivenAnAccountsDevicesConnected_WhenItsVaultIsMoved_ThenEachIsToldVaultMovedWithWhereTo()
    {
        // Arrange
        var server = StartServer();
        var identity = Guid.NewGuid();
        var laptop = await SignInDeviceAsync(server, identity);
        var phone = await SignInDeviceAsync(server, identity);
        await using var connection = Connect(server, phone.Access.Token);
        var received = new HashSet<string>();
        connection.On<System.Text.Json.JsonElement>(SyncHubLiveConnections.VaultMoved, message =>
        {
            lock (received)
            {
                received.Add(message.GetProperty("moved").GetProperty("address").GetString()!);
            }
        });
        var move = new ArturRios.Mosaic.Shared.Moving.VaultMoveOutput
        {
            Kind = "Server",
            Address = "https://mosaic.example.org",
            DeviceId = laptop.DeviceId,
            DeviceName = "Laptop"
        };

        // Act: the hub joins the groups just after the handshake, so the message is sent until it arrives.
        await connection.StartAsync(Token);
        var live = server.Services.GetRequiredService<ArturRios.Mosaic.Shared.Sync.ILiveConnections>();
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline && Count(received) < 1)
        {
            await live.VaultMovedAsync(laptop.AccountId, move, Token);
            await Task.Delay(100, Token);
        }

        // Assert
        Assert.Equal(["https://mosaic.example.org"], received);
    }

    [FunctionalFact]
    public async Task GivenAForgedToken_WhenADeviceConnects_ThenTheConnectionIsRefused()
    {
        // Arrange
        var server = StartServer();
        await using var connection = Connect(server, "forged.token.value");

        // Act
        var connecting = () => connection.StartAsync(Token);

        // Assert
        var refused = await Assert.ThrowsAsync<HttpRequestException>(connecting);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }
}
