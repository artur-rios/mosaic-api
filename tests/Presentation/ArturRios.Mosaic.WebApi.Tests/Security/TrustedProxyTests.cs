using System.Net;
using ArturRios.Mosaic.WebApi.Configuration;
using ArturRios.Mosaic.WebApi.Metrics;
using ArturRios.Mosaic.WebApi.RateLimiting;
using ArturRios.Util.Test.Attributes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.WebApi.Tests.Security;

// Who the API believes its caller is: the anonymous endpoints' rate limits partition on it, and it is the address the
// server names to Heimdall with its caller key (HeimdallCallerHeadersHandler). The rules are moneta-api's and
// heimdall-api's. The hosts below carry the real EdgePipeline and the forwarded-headers options Startup applies, the
// standard pipeline's second pass of the middleware, and one step in front that stamps the address a real connection
// would carry (the in-memory server has none): Traefik's, or a stranger's.
public class TrustedProxyTests
{
    private const string Traefik = "172.18.0.2";
    private const string DockerNetworks = "172.16.0.0/12";
    private const string Caller = "203.0.113.7";
    private const string OtherVisitor = "203.0.113.8";
    private const string Forged = "198.51.100.1";

    // Inside one of the ranges Cloudflare publishes: the connection Traefik saw behind the proxy.
    private const string CloudflareEdge = "172.70.1.1";

    [UnitFact]
    public async Task GivenTheTrustedProxy_WhenTheCallerForgedAnEarlierHop_ThenOnlyTheHopTraefikSawIsUsed()
    {
        // Arrange
        await using var app = await StartAsync(behindCloudflare: false, remoteAddress: Traefik);

        // Act
        var client = await GetClientAsync(app, $"{Forged}, {Caller}");

        // Assert
        Assert.Equal(Caller, client);
    }

    [UnitFact]
    public async Task GivenCloudflareNotDeclared_WhenTraefikForwardsTwoEntries_ThenTheEdgeIsTheClient()
    {
        // Arrange: without the setting the API cannot know an edge stands in front, and reads the last hop.
        await using var app = await StartAsync(behindCloudflare: false, remoteAddress: Traefik);

        // Act
        var client = await GetClientAsync(app, $"{Caller}, {CloudflareEdge}");

        // Assert
        Assert.Equal(CloudflareEdge, client);
    }

    [UnitFact]
    public async Task GivenCloudflareInFront_WhenTraefikForwardsAVisitor_ThenTheVisitorIsTheClient()
    {
        // Arrange
        await using var app = await StartAsync(behindCloudflare: true, remoteAddress: Traefik);

        // Act
        var client = await GetClientAsync(app, $"{Caller}, {CloudflareEdge}");

        // Assert
        Assert.Equal(Caller, client);
    }

    [UnitFact]
    public async Task GivenCloudflareInFront_WhenTheVisitorForgedAnEntry_ThenTheForgedEntryIsNotTheClient()
    {
        // Arrange: Cloudflare appends the visitor after whatever the visitor sent.
        await using var app = await StartAsync(behindCloudflare: true, remoteAddress: Traefik);

        // Act
        var client = await GetClientAsync(app, $"{Forged}, {Caller}, {CloudflareEdge}");

        // Assert
        Assert.Equal(Caller, client);
    }

    [UnitFact]
    public async Task GivenCloudflareInFront_WhenTheVisitorIsInsideATrustedNetwork_ThenTheForgedEntryIsStillNotTheClient()
    {
        // Arrange: the middleware runs twice, and a visitor inside a trusted network would let the second pass read
        // one entry further left, the forged one.
        const string insideTrustedNetwork = "172.18.0.9";
        await using var app = await StartAsync(behindCloudflare: true, remoteAddress: Traefik);

        // Act
        var client = await GetClientAsync(app, $"{Forged}, {insideTrustedNetwork}, {CloudflareEdge}");

        // Assert
        Assert.Equal(insideTrustedNetwork, client);
    }

    [UnitFact]
    public async Task GivenCloudflareInFront_WhenTwoVisitorsShareAnEdge_ThenEachIsCountedApart()
    {
        // Arrange
        await using var app = await StartAsync(behindCloudflare: true, remoteAddress: Traefik);

        // Act
        var first = await GetAsync(app, "/partition", $"{Caller}, {CloudflareEdge}");
        var second = await GetAsync(app, "/partition", $"{OtherVisitor}, {CloudflareEdge}");

        // Assert
        Assert.Equal(RateLimitingConfiguration.PartitionKey(IPAddress.Parse(Caller)), first);
        Assert.Equal(RateLimitingConfiguration.PartitionKey(IPAddress.Parse(OtherVisitor)), second);
    }

    [UnitFact]
    public async Task GivenCloudflareInFront_WhenAClientReachesTraefikDirectly_ThenTheClientIsCounted()
    {
        // Arrange: from outside Cloudflare's ranges Traefik writes the connection's address alone.
        await using var app = await StartAsync(behindCloudflare: true, remoteAddress: Traefik);

        // Act
        var client = await GetClientAsync(app, Caller);

        // Assert
        Assert.Equal(Caller, client);
    }

    [UnitFact]
    public async Task GivenCloudflareInFront_WhenAnUntrustedConnectionSendsEntries_ThenTheyAreIgnored()
    {
        // Arrange
        await using var app = await StartAsync(behindCloudflare: true, remoteAddress: Caller);

        // Act
        var client = await GetClientAsync(app, $"{Forged}, {OtherVisitor}, {CloudflareEdge}");

        // Assert
        Assert.Equal(Caller, client);
    }

    [UnitFact]
    public async Task GivenCloudflareDeclaredButNoProxyTrusted_WhenEntriesArrive_ThenTheConnectionIsTheClient()
    {
        // Arrange
        await using var app = await StartAsync(behindCloudflare: true, remoteAddress: Traefik, trustedNetworks: []);

        // Act
        var client = await GetClientAsync(app, $"{Caller}, {CloudflareEdge}");

        // Assert
        Assert.Equal(Traefik, client);
    }

    [UnitFact]
    public async Task GivenNoProxyTrusted_WhenAStrangerSendsForwardedFor_ThenTheHeaderIsIgnored()
    {
        // Arrange: empty lists must not mean "everyone" (the middleware only checks the connection when one has
        // entries), or a caller could choose the address it is rate limited under.
        await using var app = await StartAsync(behindCloudflare: false, remoteAddress: Caller, trustedNetworks: []);

        // Act
        var client = await GetClientAsync(app, Forged);

        // Assert
        Assert.Equal(Caller, client);
    }

    private static Task<string> GetClientAsync(WebApplication app, string forwardedFor) =>
        GetAsync(app, "/client", forwardedFor);

    private static async Task<string> GetAsync(WebApplication app, string path, string forwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Forwarded-For", forwardedFor);

        var response = await app.GetTestClient().SendAsync(request);

        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<WebApplication> StartAsync(
        bool behindCloudflare, string remoteAddress, IReadOnlyList<System.Net.IPNetwork>? trustedNetworks = null)
    {
        var networks = trustedNetworks ?? [System.Net.IPNetwork.Parse(DockerNetworks)];
        var forwarding = new TrustedForwardedHeaders([], networks, behindCloudflare);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.Configure<ForwardedHeadersOptions>(forwarding.Apply);
        builder.Services.AddSingleton<IStartupFilter>(new ConnectionStamp(remoteAddress));
        builder.Services.AddSingleton<IStartupFilter>(new EdgePipeline(MetricsOptions.Disabled, forwarding));

        var app = builder.Build();

        app.UseForwardedHeaders();
        app.MapGet("/client", (HttpContext context) => context.Connection.RemoteIpAddress?.ToString());
        app.MapGet("/partition",
            (HttpContext context) => RateLimitingConfiguration.PartitionKey(context.Connection.RemoteIpAddress));

        await app.StartAsync();

        return app;
    }

    // Registered first, so it wraps EdgePipeline: the address a real connection would carry.
    private sealed class ConnectionStamp(string remoteAddress) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextStep) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(remoteAddress);

                return nextStep(context);
            });

            next(app);
        };
    }
}
