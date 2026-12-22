using System.Net;
using ArturRios.Mosaic.Infrastructure.CalendarFeeds;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.CalendarFeeds;

public class PublicAddressesTests
{
    [UnitTheory]
    // IPv4: this network, private, shared (carrier-grade NAT), loopback, link-local, the IETF's, documentation,
    // the 6to4 relay, benchmarking, multicast, reserved and broadcast (IANA's special-purpose registry).
    [InlineData("0.0.0.0")]
    [InlineData("0.255.255.255")]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.254")]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("169.254.169.254")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.0.0.8")]
    [InlineData("192.0.2.10")]
    [InlineData("192.88.99.1")]
    [InlineData("192.168.1.1")]
    [InlineData("198.18.0.1")]
    [InlineData("198.19.255.254")]
    [InlineData("198.51.100.7")]
    [InlineData("203.0.113.9")]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.250")]
    [InlineData("240.0.0.1")]
    [InlineData("255.255.255.255")]
    // IPv6: unspecified, loopback, IPv4-compatible, discard, the IETF's (Teredo), documentation, 6to4, unique local,
    // link-local, site-local, multicast, the local-use NAT64 prefix, and anything outside global unicast.
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("::127.0.0.1")]
    [InlineData("100::1")]
    [InlineData("2001::1")]
    [InlineData("2001:1ff::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2002:c000:204::1")]
    [InlineData("3fff::1")]
    [InlineData("5f00::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("fe80::1")]
    [InlineData("fe80::1%2")]
    [InlineData("fec0::1")]
    [InlineData("ff02::1")]
    [InlineData("64:ff9b:1::1")]
    [InlineData("4000::1")]
    // IPv4 inside IPv6: mapped and the NAT64 well-known prefix are read as the IPv4 address they carry.
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.1.2.3")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("64:ff9b::192.168.0.1")]
    [InlineData("64:ff9b::a9fe:a9fe")]
    public void GivenAnAddressOnAPrivateOrLocalNetwork_WhenChecked_ThenItIsNotPublic(string address)
    {
        // Act
        var isPublic = PublicAddresses.IsPublic(IPAddress.Parse(address));

        // Assert
        Assert.False(isPublic);
    }

    [UnitTheory]
    [InlineData("1.1.1.1")]
    [InlineData("8.8.8.8")]
    [InlineData("9.255.255.255")]
    [InlineData("11.0.0.1")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.1")]
    [InlineData("126.255.255.255")]
    [InlineData("128.0.0.1")]
    [InlineData("169.253.255.255")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.1")]
    [InlineData("192.0.1.255")]
    [InlineData("192.167.255.255")]
    [InlineData("192.169.0.1")]
    [InlineData("198.17.255.255")]
    [InlineData("198.20.0.1")]
    [InlineData("223.255.255.254")]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2a00:1450:4001:80b::200e")]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("64:ff9b::808:808")]
    public void GivenAnAddressOnThePublicInternet_WhenChecked_ThenItIsPublic(string address)
    {
        // Act
        var isPublic = PublicAddresses.IsPublic(IPAddress.Parse(address));

        // Assert
        Assert.True(isPublic);
    }
}
