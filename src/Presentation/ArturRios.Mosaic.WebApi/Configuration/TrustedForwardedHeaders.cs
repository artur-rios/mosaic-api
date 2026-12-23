using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace ArturRios.Mosaic.WebApi.Configuration;

/// <summary>
///     Who the API believes its caller is: <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c> are read only from the
///     proxies of <c>MOSAIC_TRUSTED_PROXIES</c>, one hop deep, because Traefik appends the address it saw to whatever
///     the client sent and only that last entry is vouched for.
/// </summary>
/// <remarks>
///     <para>
///         Behind Cloudflare (<c>MOSAIC_CLOUDFLARE_PROXIED</c>) that last entry is an edge address unrelated visitors
///         share. Traefik keeps the header only from Cloudflare's ranges, and Cloudflare appends the visitor to
///         whatever the visitor sent, so the header reads <c>[forged,] visitor, edge</c>:
///         <see cref="KeepOnlyTheVisitor" /> leaves the visitor alone in it before the middleware reads it. From
///         anywhere else Traefik writes the connection's address alone, one entry, which is left as it is.
///     </para>
///     <para>
///         Raising the middleware's <c>ForwardLimit</c> instead is not safe here: it runs twice (EdgePipeline, then the
///         standard pipeline), and a visitor inside a trusted network would let the second pass read the forged entry.
///         The rules are heimdall-api's (<c>TrustedProxyOptions</c>) and moneta-api's.
///     </para>
/// </remarks>
public sealed class TrustedForwardedHeaders(
    IReadOnlyList<IPAddress> proxies, IReadOnlyList<System.Net.IPNetwork> networks, bool behindCloudflare)
{
    public IReadOnlyList<IPAddress> Proxies { get; } = proxies;
    public IReadOnlyList<System.Net.IPNetwork> Networks { get; } = networks;

    /// <summary>Whether any proxy is trusted, and so whether the headers are believed at all.</summary>
    public bool Configured => Proxies.Count > 0 || Networks.Count > 0;

    /// <summary>Whether the header is reduced to the visitor Cloudflare reported: declared, and a proxy is trusted.</summary>
    public bool KeepsOnlyTheVisitor => Configured && behindCloudflare;

    /// <summary>
    ///     Reads the client address and scheme from the trusted proxies only, replacing ASP.NET Core's loopback
    ///     defaults: the list says exactly who is trusted. With none, no forwarded header is read at all: the
    ///     middleware checks the connection only when a list has entries, so empty lists would believe everyone.
    /// </summary>
    public void Apply(ForwardedHeadersOptions options)
    {
        options.ForwardedHeaders = Configured
            ? ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
            : ForwardedHeaders.None;
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();

        foreach (var proxy in Proxies)
        {
            options.KnownProxies.Add(proxy);
        }

        foreach (var network in Networks)
        {
            options.KnownIPNetworks.Add(network);
        }
    }

    /// <summary>
    ///     Reduces <c>X-Forwarded-For</c> to the entry Cloudflare appended, the one before the address Traefik saw. A
    ///     header of one entry did not come through Cloudflare and is left as it is. Everything further left came from
    ///     the visitor, so it is removed rather than left for the middleware's second pass to find.
    /// </summary>
    public static void KeepOnlyTheVisitor(IHeaderDictionary headers)
    {
        var entries = headers.GetCommaSeparatedValues(ForwardedHeadersDefaults.XForwardedForHeaderName);

        if (entries.Length > 1)
        {
            headers[ForwardedHeadersDefaults.XForwardedForHeaderName] = entries[^2];
        }
    }
}
