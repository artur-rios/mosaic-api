using System.Net;
using System.Net.Sockets;

namespace ArturRios.Mosaic.Infrastructure.CalendarFeeds;

/// <summary>Opens a TCP connection to an address that was checked: the system's sockets, or a test's.</summary>
public delegate ValueTask<Stream> AddressConnector(IPEndPoint endpoint, CancellationToken cancellationToken);

/// <summary>
///     How the pass-through's HTTP client connects (its <see cref="SocketsHttpHandler.ConnectCallback" />, UC-43 AF-02):
///     every connection, the first request's and each redirect's alike, resolves its host once, refuses it unless every
///     address the host has is public (<see cref="PublicAddresses" />), and connects to one of the addresses it checked.
/// </summary>
/// <remarks>
///     Nothing resolves the host again between the check and the connection, so a DNS answer that changes in between (DNS
///     rebinding) cannot slip a private address through; and a host whose answer mixes public and private addresses is
///     refused whole. An address written in the URL is checked as it is, without a lookup. Only the end-to-end tests'
///     hosts (<see cref="CalendarFeedOptions.TestHosts" />, honoured in their environment alone) are connected unchecked.
/// </remarks>
public sealed class PublicAddressConnector(
    IHostAddressResolver resolver,
    CalendarFeedOptions options,
    AddressConnector? connect = null)
{
    private readonly AddressConnector _connect = connect ?? ConnectSocketAsync;

    /// <summary>The handler's callback: connects to the request's host and port.</summary>
    public ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken) =>
        ConnectAsync(context.DnsEndPoint, cancellationToken);

    /// <summary>
    ///     Connects to <paramref name="endpoint" />'s host on its port, through the first checked address that answers.
    ///     <see cref="AddressNotPublicException" /> when the host is not on the public internet; a
    ///     <see cref="SocketException" /> when it has no address or none answers.
    /// </summary>
    public async ValueTask<Stream> ConnectAsync(DnsEndPoint endpoint, CancellationToken cancellationToken)
    {
        var host = endpoint.Host.TrimStart('[').TrimEnd(']');
        var addresses = IPAddress.TryParse(host, out var literal)
            ? [literal]
            : await resolver.ResolveAsync(host, cancellationToken);

        if (addresses.Length == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        if (!options.IsTestHost(host) && !addresses.All(PublicAddresses.IsPublic))
        {
            throw new AddressNotPublicException();
        }

        SocketException? refused = null;

        foreach (var address in addresses)
        {
            try
            {
                return await _connect(new IPEndPoint(address, endpoint.Port), cancellationToken);
            }
            catch (SocketException exception)
            {
                refused = exception;
            }
        }

        throw refused!;
    }

    private static async ValueTask<Stream> ConnectSocketAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

        try
        {
            await socket.ConnectAsync(endpoint, cancellationToken);

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();

            throw;
        }
    }
}
