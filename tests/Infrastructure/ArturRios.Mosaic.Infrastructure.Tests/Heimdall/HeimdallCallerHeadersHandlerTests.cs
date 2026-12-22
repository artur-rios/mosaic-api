using System.Net;
using ArturRios.Mosaic.Infrastructure.Heimdall;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Util.Test.Attributes;
using Microsoft.AspNetCore.Http;

namespace ArturRios.Mosaic.Infrastructure.Tests.Heimdall;

public class HeimdallCallerHeadersHandlerTests
{
    private static async Task<HttpRequestMessage> SendAsync(string? callerKey, IPAddress? clientAddress,
        Action<HttpRequestMessage>? prepare = null)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = clientAddress;
        var accessor = new HttpContextAccessor { HttpContext = clientAddress is null ? null : context };
        var stub = new StubHandler(HttpStatusCode.OK);
        var handler = new HeimdallCallerHeadersHandler(accessor, new HeimdallOptions { CallerKey = callerKey })
        {
            InnerHandler = stub
        };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://heimdall.test/") };
        var request = new HttpRequestMessage(HttpMethod.Post, "api/auth/login");
        prepare?.Invoke(request);

        await client.SendAsync(request, TestContext.Current.CancellationToken);

        return stub.Requests.Single();
    }

    private static string? Header(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out var values) ? values.Single() : null;

    [UnitFact]
    public async Task GivenACallerKeyAndAnEndUser_WhenARequestIsSent_ThenItNamesTheEndUsersAddressWithTheKey()
    {
        // Act
        var sent = await SendAsync(TestSettings.CallerKey, IPAddress.Parse("203.0.113.7"));

        // Assert
        Assert.Equal(TestSettings.CallerKey, Header(sent, HeimdallCallerHeadersHandler.CallerKeyHeader));
        Assert.Equal("203.0.113.7", Header(sent, HeimdallCallerHeadersHandler.ClientAddressHeader));
    }

    [UnitFact]
    public async Task GivenAnIPv4AddressMappedToIPv6_WhenARequestIsSent_ThenTheIPv4AddressIsNamed()
    {
        // Act
        var sent = await SendAsync(TestSettings.CallerKey, IPAddress.Parse("203.0.113.7").MapToIPv6());

        // Assert
        Assert.Equal("203.0.113.7", Header(sent, HeimdallCallerHeadersHandler.ClientAddressHeader));
    }

    [UnitFact]
    public async Task GivenNoCallerKey_WhenARequestIsSent_ThenNeitherHeaderIsSentEvenIfSetBefore()
    {
        // Act
        var sent = await SendAsync(null, IPAddress.Parse("203.0.113.7"), request =>
        {
            request.Headers.Add(HeimdallCallerHeadersHandler.CallerKeyHeader, "planted");
            request.Headers.Add(HeimdallCallerHeadersHandler.ClientAddressHeader, "198.51.100.1");
        });

        // Assert
        Assert.Null(Header(sent, HeimdallCallerHeadersHandler.CallerKeyHeader));
        Assert.Null(Header(sent, HeimdallCallerHeadersHandler.ClientAddressHeader));
    }

    [UnitFact]
    public async Task GivenNoRequestBeingServed_WhenARequestIsSent_ThenNoAddressIsNamed()
    {
        // Act
        var sent = await SendAsync(TestSettings.CallerKey, null);

        // Assert
        Assert.Null(Header(sent, HeimdallCallerHeadersHandler.CallerKeyHeader));
        Assert.Null(Header(sent, HeimdallCallerHeadersHandler.ClientAddressHeader));
    }
}
