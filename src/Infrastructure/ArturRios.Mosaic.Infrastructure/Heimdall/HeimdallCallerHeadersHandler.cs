using System.Net;
using Microsoft.AspNetCore.Http;

namespace ArturRios.Mosaic.Infrastructure.Heimdall;

/// <summary>
///     Tells Heimdall which end user a call is made for (Operations &amp; Infrastructure Document §3). Heimdall
///     rate-limits its anonymous endpoints by address, and every Mosaic user reaches it from the server's, so
///     without this the whole instance shares one budget. With <c>MOSAIC_HEIMDALL_CALLER_KEY</c> set, each call
///     names the address of the user whose request is being served; the headers grant nothing else.
/// </summary>
/// <remarks>
///     The address is <c>Connection.RemoteIpAddress</c>, the client's own once the server's forwarded-headers
///     handling has run with its trusted proxies. The key is never logged. Headers already on a request are
///     always replaced, or removed when nothing is sent, so nothing else can choose what reaches Heimdall.
/// </remarks>
public sealed class HeimdallCallerHeadersHandler(IHttpContextAccessor accessor, HeimdallOptions options)
    : DelegatingHandler
{
    public const string CallerKeyHeader = "X-Heimdall-Caller-Key";
    public const string ClientAddressHeader = "X-Heimdall-Client-Address";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        request.Headers.Remove(CallerKeyHeader);
        request.Headers.Remove(ClientAddressHeader);

        if (options.CallerKey is { Length: > 0 } key && accessor.HttpContext?.Connection.RemoteIpAddress is { } address)
        {
            request.Headers.Add(CallerKeyHeader, key);
            request.Headers.Add(ClientAddressHeader, Normalize(address).ToString());
        }

        return base.SendAsync(request, cancellationToken);
    }

    private static IPAddress Normalize(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
