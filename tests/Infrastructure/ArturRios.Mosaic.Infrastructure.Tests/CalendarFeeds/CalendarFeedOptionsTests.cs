using ArturRios.Mosaic.Infrastructure.CalendarFeeds;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.CalendarFeeds;

public class CalendarFeedOptionsTests
{
    [UnitFact]
    public void GivenNoCalendarFeedSetting_WhenRead_ThenEachFetchIsBoundedTo10MiBAnd20SecondsAndNoHostIsExempt()
    {
        // Arrange
        var reader = TestSettings.Reader(new Dictionary<string, string?>());

        // Act
        var options = CalendarFeedOptions.Read(reader, "Production");

        // Assert
        Assert.Equal(10 * 1024 * 1024, options.MaxBytes);
        Assert.Equal(TimeSpan.FromSeconds(20), options.Timeout);
        Assert.Equal(3, CalendarFeedOptions.MaxRedirects);
        Assert.Empty(options.TestHosts);
        Assert.Empty(reader.Problems);
    }

    [UnitFact]
    public void GivenBothBounds_WhenRead_ThenEachFetchIsBoundedByThem()
    {
        // Arrange
        var reader = TestSettings.Reader(new Dictionary<string, string?>
        {
            ["MOSAIC_CALENDAR_FEED_MAX_BYTES"] = "2048",
            ["MOSAIC_CALENDAR_FEED_TIMEOUT_SECONDS"] = "5"
        });

        // Act
        var options = CalendarFeedOptions.Read(reader, "Production");

        // Assert
        Assert.Equal(2048, options.MaxBytes);
        Assert.Equal(TimeSpan.FromSeconds(5), options.Timeout);
        Assert.Empty(reader.Problems);
    }

    [UnitTheory]
    [InlineData("MOSAIC_CALENDAR_FEED_MAX_BYTES", "1023", "is not a whole number from 1024 to 104857600")]
    [InlineData("MOSAIC_CALENDAR_FEED_MAX_BYTES", "ten megabytes", "is not a whole number from 1024 to 104857600")]
    [InlineData("MOSAIC_CALENDAR_FEED_TIMEOUT_SECONDS", "0", "is not a whole number from 1 to 120")]
    [InlineData("MOSAIC_CALENDAR_FEED_TIMEOUT_SECONDS", "121", "is not a whole number from 1 to 120")]
    public void GivenABoundOutOfItsRange_WhenRead_ThenItIsAProblemNamingTheSettingNotItsValue(string name, string value,
        string problem)
    {
        // Arrange
        var reader = TestSettings.Reader(new Dictionary<string, string?> { [name] = value });

        // Act
        CalendarFeedOptions.Read(reader, "Production");

        // Assert
        Assert.Equal($"{name} {problem}", Assert.Single(reader.Problems));
    }

    [UnitFact]
    public void GivenTestHostsInTheE2EEnvironment_WhenRead_ThenThoseHostsAreExemptFromTheNetworkCheck()
    {
        // Arrange
        var reader = TestSettings.Reader(new Dictionary<string, string?>
        {
            ["MOSAIC_CALENDAR_FEED_TEST_HOSTS"] = " Calendar-Feed , 127.0.0.1,[::1]"
        });

        // Act
        var options = CalendarFeedOptions.Read(reader, "E2E");

        // Assert
        Assert.Equal(["127.0.0.1", "::1", "calendar-feed"], options.TestHosts.Order(StringComparer.Ordinal));
        Assert.True(options.IsTestHost("CALENDAR-FEED"));
        Assert.True(options.IsTestHost("[::1]"));
        Assert.False(options.IsTestHost("calendar-feed.example"));
        Assert.Empty(reader.Problems);
    }

    [UnitTheory]
    [InlineData("Production")]
    [InlineData("Development")]
    [InlineData("local")]
    [InlineData("Homologation")]
    public void GivenTestHostsOutsideTheE2EEnvironment_WhenRead_ThenItIsAProblemAndNoHostIsExempt(string environment)
    {
        // Arrange
        var reader = TestSettings.Reader(new Dictionary<string, string?> { ["MOSAIC_CALENDAR_FEED_TEST_HOSTS"] = "calendar-feed" });

        // Act
        var options = CalendarFeedOptions.Read(reader, environment);

        // Assert
        Assert.Empty(options.TestHosts);
        Assert.Equal("MOSAIC_CALENDAR_FEED_TEST_HOSTS is for the end-to-end tests only: it is refused outside the E2E environment",
            Assert.Single(reader.Problems));
    }

    [UnitFact]
    public void GivenATestHostThatIsNoHostName_WhenRead_ThenItIsAProblem()
    {
        // Arrange
        var reader = TestSettings.Reader(new Dictionary<string, string?>
        {
            ["MOSAIC_CALENDAR_FEED_TEST_HOSTS"] = "http://calendar-feed:8080/"
        });

        // Act
        var options = CalendarFeedOptions.Read(reader, "E2E");

        // Assert
        Assert.Empty(options.TestHosts);
        Assert.Equal("MOSAIC_CALENDAR_FEED_TEST_HOSTS holds an entry that is not a host name or an address",
            Assert.Single(reader.Problems));
    }
}
