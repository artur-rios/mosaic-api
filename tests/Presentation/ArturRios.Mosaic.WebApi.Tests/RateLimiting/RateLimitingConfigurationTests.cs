using System.Net;
using ArturRios.Mosaic.WebApi.RateLimiting;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.WebApi.Tests.RateLimiting;

public class RateLimitingConfigurationTests
{
    [UnitTheory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:1234:5678:9abc:def0:1234:5678", "2001:db8:1234:5600::/56")]
    [InlineData("2001:db8:1234:56ff::1", "2001:db8:1234:5600::/56")]
    public void GivenAnAddress_WhenItsPartitionIsComputed_ThenAnIPv6CustomerIsOneCaller(string address, string expected)
    {
        // Arrange
        var ip = IPAddress.Parse(address);

        // Act
        var key = RateLimitingConfiguration.PartitionKey(ip);

        // Assert
        Assert.Equal(expected, key);
    }

    [UnitFact]
    public void GivenNoAddress_WhenItsPartitionIsComputed_ThenItIsTheUnknownCallersPartition()
    {
        // Arrange
        IPAddress? address = null;

        // Act
        var key = RateLimitingConfiguration.PartitionKey(address);

        // Assert
        Assert.Equal("unknown", key);
    }
}
