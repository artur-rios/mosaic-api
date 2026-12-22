using System.Net;
using System.Net.Sockets;

namespace ArturRios.Mosaic.Infrastructure.CalendarFeeds;

/// <summary>
///     Whether an address is on the public internet (UC-43 AF-02, FR-CA-11): the pass-through reaches nothing else, so a
///     caller cannot use it to reach the server's own machine, its network or a cloud's metadata service.
/// </summary>
/// <remarks>
///     <para>
///         IPv4: every block of IANA's special-purpose registry that is not globally reachable is refused, which covers
///         "this network" (0/8), private (10/8, 172.16/12, 192.168/16), carrier-grade NAT (100.64/10), loopback (127/8),
///         link-local (169.254/16, cloud metadata among it), the IETF's (192.0.0/24), documentation (192.0.2/24,
///         198.51.100/24, 203.0.113/24), the old 6to4 relay (192.88.99/24) and benchmarking (198.18/15); and multicast
///         (224/4), reserved (240/4) and broadcast.
///     </para>
///     <para>
///         IPv6: only global unicast (2000::/3) is public, less its special blocks: the IETF's (2001::/23, Teredo among
///         them), documentation (2001:db8::/32, 3fff::/20), 6to4 (2002::/16) and SRv6 (5f00::/16). Everything outside
///         2000::/3 is refused (unspecified, loopback, IPv4-compatible, discard, unique local, link-local, site-local,
///         multicast, the local-use NAT64 prefix), except an IPv4-mapped address (::ffff:0:0/96) and the well-known NAT64
///         prefix (64:ff9b::/96), which are judged by the IPv4 address they carry.
///     </para>
/// </remarks>
public static class PublicAddresses
{
    private static readonly IPNetwork[] s_refusedV4 =
    [
        IPNetwork.Parse("0.0.0.0/8"),
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.0.0.0/24"),
        IPNetwork.Parse("192.0.2.0/24"),
        IPNetwork.Parse("192.88.99.0/24"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("198.18.0.0/15"),
        IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"),
        IPNetwork.Parse("224.0.0.0/4"),
        IPNetwork.Parse("240.0.0.0/4")
    ];

    private static readonly IPNetwork s_globalUnicast = IPNetwork.Parse("2000::/3");

    private static readonly IPNetwork s_nat64 = IPNetwork.Parse("64:ff9b::/96");

    private static readonly IPNetwork[] s_refusedV6 =
    [
        IPNetwork.Parse("2001::/23"),
        IPNetwork.Parse("2001:db8::/32"),
        IPNetwork.Parse("2002::/16"),
        IPNetwork.Parse("3fff::/20"),
        IPNetwork.Parse("5f00::/16")
    ];

    /// <summary>Whether <paramref name="address" /> is on the public internet.</summary>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !s_refusedV4.Any(network => network.Contains(address));
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            return IsPublic(address.MapToIPv4());
        }

        // Without its scope (a link-local zone), so the networks compare the address alone.
        var unscoped = new IPAddress(address.GetAddressBytes());

        if (s_nat64.Contains(unscoped))
        {
            return IsPublic(new IPAddress(unscoped.GetAddressBytes()[12..]));
        }

        return s_globalUnicast.Contains(unscoped) && !s_refusedV6.Any(network => network.Contains(unscoped));
    }
}
