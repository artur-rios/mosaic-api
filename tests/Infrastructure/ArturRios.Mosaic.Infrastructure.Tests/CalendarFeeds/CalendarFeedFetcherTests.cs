using System.Net;
using System.Net.Http.Headers;
using ArturRios.Mosaic.Infrastructure.CalendarFeeds;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Mosaic.Shared.Calendar;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.Logging.Abstractions;

namespace ArturRios.Mosaic.Infrastructure.Tests.CalendarFeeds;

public class CalendarFeedFetcherTests
{
    private const string Feed = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nEND:VCALENDAR\r\n";

    private static readonly Uri s_address = new("https://calendar.example/private/basic.ics");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static CalendarFeedFetcher Fetcher(StubHandler handler, CalendarFeedOptions? options = null) =>
        new(new StubHttpClientFactory(handler), options ?? new CalendarFeedOptions(),
            NullLogger<CalendarFeedFetcher>.Instance);

    private static HttpResponseMessage Ok(string body = Feed) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static HttpResponseMessage Redirect(HttpStatusCode status, string? location)
    {
        var response = new HttpResponseMessage(status);
        if (location is not null)
        {
            response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        }

        return response;
    }

    /// <summary>A handler that answers each request with the next of <paramref name="answers" />.</summary>
    private static StubHandler Answering(params Func<HttpResponseMessage>[] answers)
    {
        var next = 0;

        return new StubHandler((_, _) => Task.FromResult(answers[Math.Min(next++, answers.Length - 1)]()));
    }

    /// <summary>A stream that gives a few bytes, then waits until it is cancelled.</summary>
    private sealed class StallingStream : Stream
    {
        private bool _gave;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_gave)
            {
                _gave = true;
                buffer.Span[0] = (byte)'B';

                return 1;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);

            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [UnitFact]
    public async Task GivenAFeedThatAnswers_WhenFetched_ThenItsBytesAreAnsweredFromOneGet()
    {
        // Arrange
        var handler = Answering(() => Ok());

        // Act
        var result = await Fetcher(handler).FetchAsync(s_address, Token);

        // Assert
        Assert.Equal(CalendarFeedOutcome.Fetched, result.Outcome);
        Assert.Equal(Feed, System.Text.Encoding.UTF8.GetString(result.Content!));
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(s_address, request.RequestUri);
        Assert.Contains(request.Headers.Accept, accept => accept.MediaType == "text/calendar");
    }

    [UnitFact]
    public async Task GivenThreeRedirects_WhenFetched_ThenEachIsFollowedFromWhereItPoints()
    {
        // Arrange
        var handler = Answering(
            () => Redirect(HttpStatusCode.MovedPermanently, "https://moved.example/a.ics"),
            () => Redirect(HttpStatusCode.Found, "/b.ics"),
            () => Redirect(HttpStatusCode.TemporaryRedirect, "c.ics?x=1"),
            () => Ok());

        // Act
        var result = await Fetcher(handler).FetchAsync(s_address, Token);

        // Assert
        Assert.Equal(CalendarFeedOutcome.Fetched, result.Outcome);
        Assert.Equal(
            ["https://calendar.example/private/basic.ics", "https://moved.example/a.ics", "https://moved.example/b.ics",
                "https://moved.example/c.ics?x=1"],
            handler.Requests.Select(request => request.RequestUri!.AbsoluteUri));
    }

    [UnitFact]
    public async Task GivenAFourthRedirect_WhenFetched_ThenItIsNotFollowed()
    {
        // Arrange
        var handler = Answering(() => Redirect(HttpStatusCode.Redirect, "https://calendar.example/again.ics"));

        // Act
        var result = await Fetcher(handler).FetchAsync(s_address, Token);

        // Assert
        Assert.Equal(CalendarFeedOutcome.TooManyRedirects, result.Outcome);
        Assert.Equal(4, handler.Requests.Count);
    }

    [UnitTheory]
    [InlineData("ftp://calendar.example/basic.ics")]
    [InlineData("file:///etc/passwd")]
    [InlineData(null)]
    public async Task GivenARedirectElsewhereThanAnHttpAddress_WhenFetched_ThenTheFeedIsUnreachable(string? location)
    {
        // Arrange
        var handler = Answering(() => Redirect(HttpStatusCode.PermanentRedirect, location));

        // Act
        var result = await Fetcher(handler).FetchAsync(s_address, Token);

        // Assert
        Assert.Equal(CalendarFeedOutcome.Unreachable, result.Outcome);
        Assert.Single(handler.Requests);
    }

    [UnitTheory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotModified)]
    public async Task GivenAnErrorStatus_WhenFetched_ThenItIsAnsweredWithThatStatus(HttpStatusCode status)
    {
        // Arrange
        var handler = new StubHandler(status, "{}");

        // Act
        var result = await Fetcher(handler).FetchAsync(s_address, Token);

        // Assert
        Assert.Equal(CalendarFeedOutcome.ErrorStatus, result.Outcome);
        Assert.Equal((int)status, result.Status);
        Assert.Null(result.Content);
    }

    [UnitFact]
    public async Task GivenALengthOverTheBound_WhenFetched_ThenItIsTooLargeBeforeTheBodyIsRead()
    {
        // Arrange
        var options = new CalendarFeedOptions { MaxBytes = 1024 };
        var handler = Answering(() =>
        {
            var response = Ok(new string('x', 10));
            response.Content.Headers.ContentLength = 1025;

            return response;
        });

        // Act
        var result = await Fetcher(handler, options).FetchAsync(s_address, Token);

        // Assert
        Assert.Equal(CalendarFeedOutcome.TooLarge, result.Outcome);
    }

    [UnitFact]
    public async Task GivenABodyLongerThanTheBoundWithoutALength_WhenFetched_ThenItIsTooLarge()
    {
        // Arrange
        var options = new CalendarFeedOptions { MaxBytes = 1024 };
        var handler = Answering(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new MemoryStream(new byte[1025]))
        });

        // Act
        var result = await Fetcher(handler, options).FetchAsync(s_address, Token);

        // Assert
        Assert.Equal(CalendarFeedOutcome.TooLarge, result.Outcome);
    }

    [UnitFact]
    public async Task GivenABodyAtTheBound_WhenFetched_ThenItIsFetched()
    {
        // Arrange
        var options = new CalendarFeedOptions { MaxBytes = 1024 };
        var handler = Answering(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new MemoryStream(new byte[1024]))
        });

        // Act
        var result = await Fetcher(handler, options).FetchAsync(s_address, Token);

        // Assert
        Assert.Equal(CalendarFeedOutcome.Fetched, result.Outcome);
        Assert.Equal(1024, result.Content!.Length);
    }

    [UnitFact]
    public async Task GivenAServerThatDoesNotAnswerInTime_WhenFetched_ThenItIsTooSlow()
    {
        // Arrange
        var options = new CalendarFeedOptions { Timeout = TimeSpan.FromMilliseconds(50) };
        var handler = new StubHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);

            return Ok();
        });

        // Act
        var result = await Fetcher(handler, options).FetchAsync(s_address, Token);

        // Assert
        Assert.Equal(CalendarFeedOutcome.TooSlow, result.Outcome);
    }

    [UnitFact]
    public async Task GivenABodyThatStopsComing_WhenFetched_ThenItIsTooSlow()
    {
        // Arrange
        var options = new CalendarFeedOptions { Timeout = TimeSpan.FromMilliseconds(50) };
        var handler = Answering(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StallingStream())
        });

        // Act
        var result = await Fetcher(handler, options).FetchAsync(s_address, Token);

        // Assert
        Assert.Equal(CalendarFeedOutcome.TooSlow, result.Outcome);
    }

    [UnitFact]
    public async Task GivenTheConnectionWasRefusedForItsAddress_WhenFetched_ThenTheAddressIsNotPublic()
    {
        // Arrange
        var handler = StubHandler.Throwing(new HttpRequestException("connect", new AddressNotPublicException()));

        // Act
        var result = await Fetcher(handler).FetchAsync(s_address, Token);

        // Assert
        Assert.Equal(CalendarFeedOutcome.AddressNotPublic, result.Outcome);
    }

    [UnitFact]
    public async Task GivenARedirectToAPrivateNetwork_WhenFetched_ThenTheAddressIsNotPublic()
    {
        // Arrange
        var next = 0;
        var handler = new StubHandler((_, _) => next++ == 0
            ? Task.FromResult(Redirect(HttpStatusCode.Found, "http://10.0.0.1/feed.ics"))
            : throw new HttpRequestException("connect", new AddressNotPublicException()));

        // Act
        var result = await Fetcher(handler).FetchAsync(s_address, Token);

        // Assert
        Assert.Equal(CalendarFeedOutcome.AddressNotPublic, result.Outcome);
        Assert.Equal(2, handler.Requests.Count);
    }

    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAServerThatCannotBeReached_WhenFetched_ThenTheFeedIsUnreachable(bool whileReading)
    {
        // Arrange
        var handler = whileReading
            ? Answering(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new FailingContent() })
            : StubHandler.Throwing(new HttpRequestException("Name or service not known"));

        // Act
        var result = await Fetcher(handler).FetchAsync(s_address, Token);

        // Assert
        Assert.Equal(CalendarFeedOutcome.Unreachable, result.Outcome);
    }

    [UnitFact]
    public async Task GivenTheCallerStopsWaiting_WhenFetched_ThenTheFetchIsCancelledRatherThanTooSlow()
    {
        // Arrange
        using var caller = new CancellationTokenSource();
        var handler = new StubHandler(async (_, cancellationToken) =>
        {
            await caller.CancelAsync();
            await Task.Delay(Timeout.Infinite, cancellationToken);

            return Ok();
        });

        // Act
        var fetching = Fetcher(handler).FetchAsync(s_address, caller.Token);

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetching);
    }

    /// <summary>Content whose body fails as a connection reset while it is read.</summary>
    private sealed class FailingContent : HttpContent
    {
        public FailingContent() => Headers.ContentType = new MediaTypeHeaderValue("text/calendar");

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new IOException("The connection was reset.");

        protected override Task<Stream> CreateContentReadStreamAsync() =>
            throw new IOException("The connection was reset.");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;

            return false;
        }
    }
}
