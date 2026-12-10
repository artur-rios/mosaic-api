using System.Net;
using System.Net.Sockets;
using ArturRios.Mosaic.Infrastructure.CalendarFeeds;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.CalendarFeeds;

public class PublicAddressConnectorTests
{
    private static readonly IPAddress s_public = IPAddress.Parse("93.184.215.14");
    private static readonly IPAddress s_otherPublic = IPAddress.Parse("2606:2800:21f:cb07:6820:80da:af6b:8b2c");
    private static readonly IPAddress s_private = IPAddress.Parse("10.0.0.5");

    private readonly List<IPEndPoint> _connected = [];

    /// <summary>A resolver that answers each lookup with the next of <paramref name="answers" />, and counts them.</summary>
    private sealed class ScriptedResolver(params IPAddress[][] answers) : IHostAddressResolver
    {
        public List<string> Lookups { get; } = [];

        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            Lookups.Add(host);

            return Task.FromResult(answers[Math.Min(Lookups.Count - 1, answers.Length - 1)]);
        }
    }

    private PublicAddressConnector Connector(IHostAddressResolver resolver, CalendarFeedOptions? options = null,
        Func<IPEndPoint, bool>? refuses = null) =>
        new(resolver, options ?? new CalendarFeedOptions(), (endpoint, _) =>
        {
            if (refuses?.Invoke(endpoint) == true)
            {
                throw new SocketException((int)SocketError.ConnectionRefused);
            }

            _connected.Add(endpoint);

            return ValueTask.FromResult<Stream>(new MemoryStream());
        });

    [UnitFact]
    public async Task GivenAHostOnThePublicInternet_WhenConnected_ThenTheConnectionGoesToTheAddressThatWasChecked()
    {
        // Arrange
        var resolver = new ScriptedResolver([s_public]);

        // Act
        await using var stream = await Connector(resolver).ConnectAsync(new DnsEndPoint("calendar.example", 443),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal([new IPEndPoint(s_public, 443)], _connected);
        Assert.Equal(["calendar.example"], resolver.Lookups);
    }

    [UnitFact]
    public async Task GivenAHostOnAPrivateNetwork_WhenConnected_ThenItIsRefusedAndNothingIsConnected()
    {
        // Arrange
        var resolver = new ScriptedResolver([s_private]);

        // Act
        var connecting = Connector(resolver).ConnectAsync(new DnsEndPoint("intranet.example", 80),
            TestContext.Current.CancellationToken).AsTask();

        // Assert
        await Assert.ThrowsAsync<AddressNotPublicException>(() => connecting);
        Assert.Empty(_connected);
    }

    [UnitFact]
    public async Task GivenAHostAnsweringBothAPublicAndAPrivateAddress_WhenConnected_ThenItIsRefused()
    {
        // Arrange
        var resolver = new ScriptedResolver([s_public, s_private]);

        // Act
        var connecting = Connector(resolver).ConnectAsync(new DnsEndPoint("mixed.example", 443),
            TestContext.Current.CancellationToken).AsTask();

        // Assert
        await Assert.ThrowsAsync<AddressNotPublicException>(() => connecting);
        Assert.Empty(_connected);
    }

    [UnitFact]
    public async Task GivenAHostWhoseAnswerChangesToAPrivateAddress_WhenConnectedTwice_ThenEachConnectionIsCheckedOnItsOwnAnswer()
    {
        // Arrange: DNS rebinding, a public answer for the check and a private one right after.
        var resolver = new ScriptedResolver([s_public], [s_private]);
        var connector = Connector(resolver);
        var token = TestContext.Current.CancellationToken;

        // Act
        await using var first = await connector.ConnectAsync(new DnsEndPoint("rebinding.example", 443), token);
        var second = connector.ConnectAsync(new DnsEndPoint("rebinding.example", 443), token).AsTask();

        // Assert
        await Assert.ThrowsAsync<AddressNotPublicException>(() => second);
        Assert.Equal([new IPEndPoint(s_public, 443)], _connected);
        Assert.Equal(2, resolver.Lookups.Count);
    }

    [UnitTheory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("[::1]")]
    [InlineData("[::ffff:192.168.0.1]")]
    [InlineData("169.254.169.254")]
    public async Task GivenAnAddressLiteralOnAPrivateOrLocalNetwork_WhenConnected_ThenItIsRefusedWithoutALookup(string host)
    {
        // Arrange
        var resolver = new ScriptedResolver([s_public]);

        // Act
        var connecting = Connector(resolver).ConnectAsync(new DnsEndPoint(host, 80), TestContext.Current.CancellationToken)
            .AsTask();

        // Assert
        await Assert.ThrowsAsync<AddressNotPublicException>(() => connecting);
        Assert.Empty(resolver.Lookups);
        Assert.Empty(_connected);
    }

    [UnitFact]
    public async Task GivenAPublicAddressLiteral_WhenConnected_ThenItIsConnectedWithoutALookup()
    {
        // Arrange
        var resolver = new ScriptedResolver([s_private]);

        // Act
        await using var stream = await Connector(resolver).ConnectAsync(new DnsEndPoint("[2606:2800:21f:cb07:6820:80da:af6b:8b2c]", 443),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal([new IPEndPoint(s_otherPublic, 443)], _connected);
        Assert.Empty(resolver.Lookups);
    }

    [UnitFact]
    public async Task GivenTheFirstCheckedAddressRefusesTheConnection_WhenConnected_ThenTheNextCheckedOneIsTried()
    {
        // Arrange
        var resolver = new ScriptedResolver([s_otherPublic, s_public]);

        // Act
        await using var stream = await Connector(resolver, refuses: endpoint => endpoint.Address.Equals(s_otherPublic))
            .ConnectAsync(new DnsEndPoint("calendar.example", 443), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal([new IPEndPoint(s_public, 443)], _connected);
    }

    [UnitFact]
    public async Task GivenEveryCheckedAddressRefusesTheConnection_WhenConnected_ThenTheLastRefusalIsThrown()
    {
        // Arrange
        var resolver = new ScriptedResolver([s_public]);

        // Act
        var connecting = Connector(resolver, refuses: _ => true)
            .ConnectAsync(new DnsEndPoint("calendar.example", 443), TestContext.Current.CancellationToken).AsTask();

        // Assert
        await Assert.ThrowsAsync<SocketException>(() => connecting);
    }

    [UnitFact]
    public async Task GivenAHostWithNoAddress_WhenConnected_ThenItIsNotFound()
    {
        // Arrange
        var resolver = new ScriptedResolver(Array.Empty<IPAddress>());

        // Act
        var connecting = Connector(resolver).ConnectAsync(new DnsEndPoint("nowhere.example", 443),
            TestContext.Current.CancellationToken).AsTask();

        // Assert
        var error = await Assert.ThrowsAsync<SocketException>(() => connecting);
        Assert.Equal(SocketError.HostNotFound, error.SocketErrorCode);
    }

    [UnitFact]
    public async Task GivenAnE2ETestHostOnAPrivateNetwork_WhenConnected_ThenItIsConnectedAndNoOtherHostIs()
    {
        // Arrange
        var options = new CalendarFeedOptions { TestHosts = new HashSet<string> { "calendar-feed" } };
        var resolver = new ScriptedResolver([s_private]);
        var connector = Connector(resolver, options);
        var token = TestContext.Current.CancellationToken;

        // Act
        await using var stream = await connector.ConnectAsync(new DnsEndPoint("Calendar-Feed", 8080), token);
        var other = connector.ConnectAsync(new DnsEndPoint("calendar-feed.example", 8080), token).AsTask();

        // Assert
        Assert.Equal([new IPEndPoint(s_private, 8080)], _connected);
        await Assert.ThrowsAsync<AddressNotPublicException>(() => other);
    }
}
