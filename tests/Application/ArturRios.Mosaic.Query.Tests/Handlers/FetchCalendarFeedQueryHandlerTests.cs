using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Shared.Calendar;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class FetchCalendarFeedQueryHandlerTests
{
    private const string Address = "https://calendar.example/private/basic.ics";

    private static readonly Guid s_account = Guid.NewGuid();
    private static readonly byte[] s_feed = "BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n"u8.ToArray();

    private readonly Mock<ICalendarFeedFetcher> _fetcher = new(MockBehavior.Strict);
    private readonly Mock<ITargetRateLimiter> _limiter = new(MockBehavior.Strict);

    public FetchCalendarFeedQueryHandlerTests()
    {
        _limiter.Setup(x => x.TryAcquire(RateLimitScopes.CalendarFeed, It.IsAny<string>())).Returns(true);
        _limiter.Setup(x => x.WindowOf(RateLimitScopes.CalendarFeed)).Returns(TimeSpan.FromHours(1));
    }

    private FetchCalendarFeedQueryHandler Handler() =>
        new(_fetcher.Object, _limiter.Object, NullLogger<FetchCalendarFeedQueryHandler>.Instance);

    private static FetchCalendarFeedQuery Query(string? address = Address, DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = s_account, DeviceKind = kind, Address = address };

    private void FetcherAnswers(CalendarFeedResult result) =>
        _fetcher.Setup(x => x.FetchAsync(It.IsAny<Uri>(), It.IsAny<CancellationToken>())).ReturnsAsync(result);

    [UnitFact]
    public async Task GivenAFeedThatAnswers_WhenFetched_ThenItsBytesAreAnsweredAndNothingElse()
    {
        // Arrange
        FetcherAnswers(CalendarFeedResult.Fetched(s_feed));

        // Act
        var output = await Handler().HandleAsync(Query($"  {Address}\n"));

        // Assert
        Assert.True(output.Success);
        Assert.Equal(s_feed, output.Data!.Content);
        Assert.Null(output.Data.Reason);
        Assert.Equal([CalendarMessages.FeedFetched], output.Messages);
        _fetcher.Verify(x => x.FetchAsync(new Uri(Address), It.IsAny<CancellationToken>()), Times.Once);
        _limiter.Verify(x => x.TryAcquire(RateLimitScopes.CalendarFeed, s_account.ToString()), Times.Once);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItAsksForAFeed_ThenItIsRefusedBeforeAnythingIsSpentOrFetched()
    {
        // Act
        var output = await Handler().HandleAsync(Query(kind: DeviceKind.Agent));

        // Assert
        Assert.False(output.Success);
        Assert.Equal([CalendarMessages.AgentDeviceCannotFetch], output.Errors);
        _fetcher.VerifyNoOtherCalls();
        _limiter.Verify(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("calendar.example/basic.ics")]
    [InlineData("/private/basic.ics")]
    [InlineData("webcal://calendar.example/basic.ics")]
    [InlineData("ftp://calendar.example/basic.ics")]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://")]
    public async Task GivenAnAddressThatIsNotHttpOrHttps_WhenFetched_ThenItIsRefusedBeforeAnythingIsSpentOrFetched(
        string? address)
    {
        // Act
        var output = await Handler().HandleAsync(Query(address));

        // Assert
        Assert.False(output.Success);
        Assert.Equal([CalendarMessages.AddressInvalid], output.Errors);
        Assert.Equal(CalendarFeedReasons.AddressInvalid, output.Data!.Reason);
        _fetcher.VerifyNoOtherCalls();
        _limiter.Verify(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenAnAddressLongerThanAnyFeedsAddress_WhenFetched_ThenItIsRefused()
    {
        // Act
        var output = await Handler().HandleAsync(Query($"https://calendar.example/{new string('a', 4096)}"));

        // Assert
        Assert.Equal([CalendarMessages.AddressInvalid], output.Errors);
        _fetcher.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenTheAccountSpentItsBudget_WhenFetched_ThenItIsRefusedWithTheWindowToWait()
    {
        // Arrange
        _limiter.Setup(x => x.TryAcquire(RateLimitScopes.CalendarFeed, s_account.ToString())).Returns(false);

        // Act
        var output = await Handler().HandleAsync(Query());

        // Assert
        Assert.False(output.Success);
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromHours(1), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
        _fetcher.VerifyNoOtherCalls();
    }

    public static TheoryData<CalendarFeedOutcome, string, string> Failures => new()
    {
        { CalendarFeedOutcome.AddressNotPublic, CalendarMessages.AddressNotPublic, CalendarFeedReasons.AddressNotPublic },
        { CalendarFeedOutcome.Unreachable, CalendarMessages.FeedUnreachable, CalendarFeedReasons.Unreachable },
        { CalendarFeedOutcome.TooManyRedirects, CalendarMessages.TooManyRedirects, CalendarFeedReasons.TooManyRedirects },
        { CalendarFeedOutcome.TooLarge, CalendarMessages.FeedTooLarge, CalendarFeedReasons.TooLarge },
        { CalendarFeedOutcome.TooSlow, CalendarMessages.FeedTooSlow, CalendarFeedReasons.TooSlow }
    };

    [UnitTheory]
    [MemberData(nameof(Failures))]
    public async Task GivenAFeedThatCannotBeFetched_WhenFetched_ThenItSaysWhyAndAnswersNoContent(
        CalendarFeedOutcome outcome, string message, string reason)
    {
        // Arrange
        FetcherAnswers(new CalendarFeedResult(outcome));

        // Act
        var output = await Handler().HandleAsync(Query());

        // Assert
        Assert.False(output.Success);
        Assert.Equal([message], output.Errors);
        Assert.Equal(reason, output.Data!.Reason);
        Assert.Null(output.Data.Status);
        Assert.Null(output.Data.Content);
    }

    [UnitFact]
    public async Task GivenAFeedAnsweringAnErrorStatus_WhenFetched_ThenItSaysWhichStatus()
    {
        // Arrange
        FetcherAnswers(CalendarFeedResult.ErrorStatus(404));

        // Act
        var output = await Handler().HandleAsync(Query());

        // Assert
        Assert.Equal([CalendarMessages.FeedErrorStatus], output.Errors);
        Assert.Equal(CalendarFeedReasons.ErrorStatus, output.Data!.Reason);
        Assert.Equal(404, output.Data.Status);
    }

    [UnitFact]
    public void GivenEveryCalendarMessage_WhenMapped_ThenEachHasItsStatus()
    {
        // Assert
        Assert.Equal(200, CalendarMessageMap.Statuses[CalendarMessages.FeedFetched]);
        Assert.Equal(400, CalendarMessageMap.Statuses[CalendarMessages.AddressInvalid]);
        Assert.Equal(403, CalendarMessageMap.Statuses[CalendarMessages.AgentDeviceCannotFetch]);
        Assert.Equal(422, CalendarMessageMap.Statuses[CalendarMessages.AddressNotPublic]);
        Assert.Equal(429, CalendarMessageMap.Statuses[IdentityMessages.TooManyAttempts]);
        Assert.Equal(502, CalendarMessageMap.Statuses[CalendarMessages.FeedUnreachable]);
        Assert.Equal(502, CalendarMessageMap.Statuses[CalendarMessages.FeedErrorStatus]);
        Assert.Equal(502, CalendarMessageMap.Statuses[CalendarMessages.TooManyRedirects]);
        Assert.Equal(502, CalendarMessageMap.Statuses[CalendarMessages.FeedTooLarge]);
        Assert.Equal(504, CalendarMessageMap.Statuses[CalendarMessages.FeedTooSlow]);
    }
}
