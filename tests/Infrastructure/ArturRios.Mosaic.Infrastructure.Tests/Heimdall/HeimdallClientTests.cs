using System.Net;
using ArturRios.Mosaic.Infrastructure.Heimdall;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Logging;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Tests.Heimdall;

public class HeimdallClientTests
{
    private const string SecretInBody = "a-password-that-must-never-be-logged";

    private sealed record Answer(string Value);

    private readonly RecordingLoggerProvider _logs = new();

    private HeimdallClient Client(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://heimdall.test/") },
            new LoggerFactory([_logs]).CreateLogger<HeimdallClient>());

    private Task<HeimdallResult<Answer>> Send(StubHandler handler) =>
        Client(handler).SendAsync<Answer>(HttpMethod.Post, "api/auth/login", new { password = SecretInBody }, "login",
            TestContext.Current.CancellationToken);

    [UnitTheory]
    [InlineData(HttpStatusCode.OK, HealthStatuses.Healthy)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HealthStatuses.Degraded)]
    [InlineData(HttpStatusCode.InternalServerError, HealthStatuses.Unhealthy)]
    [InlineData(HttpStatusCode.Found, HealthStatuses.Unhealthy)]
    public async Task GivenHeimdallsReadinessAnswer_WhenReadinessIsChecked_ThenItMapsToAHealthStatus(
        HttpStatusCode answer, string expected)
    {
        // Arrange
        var handler = new StubHandler(answer);

        // Act
        var status = await Client(handler).CheckReadinessAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expected, status);
        Assert.Equal(new Uri("http://heimdall.test/healthcheck/ready"), Assert.Single(handler.Requests).RequestUri);
    }

    [UnitTheory]
    [MemberData(nameof(TransportFailures))]
    public async Task GivenHeimdallUnreachable_WhenReadinessIsChecked_ThenItIsUnhealthy(Exception failure)
    {
        // Arrange
        var handler = StubHandler.Throwing(failure);

        // Act
        var status = await Client(handler).CheckReadinessAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HealthStatuses.Unhealthy, status);
    }

    public static TheoryData<Exception> TransportFailures() =>
    [
        new HttpRequestException("Connection refused"),
        new TaskCanceledException("The request timed out")
    ];

    [UnitTheory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task GivenAnAnswerWithinHeimdallsContract_WhenSent_ThenTheStatusAndBodyAreReturned(HttpStatusCode code)
    {
        // Arrange
        var handler = new StubHandler(code, """{"value":"answered"}""");

        // Act
        var result = await Send(handler);

        // Assert
        Assert.True(result.Answered);
        Assert.Equal((int)code, result.StatusCode);
        Assert.Equal(new Answer("answered"), result.Body);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal(new Uri("http://heimdall.test/api/auth/login"), handler.Requests[0].RequestUri);
        Assert.Contains(SecretInBody, handler.RequestBodies[0]);
    }

    [UnitFact]
    public async Task GivenAnEmptyBody_WhenSent_ThenTheStatusIsReturnedWithoutABody()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.NoContent);

        // Act
        var result = await Send(handler);

        // Assert
        Assert.True(result.Answered);
        Assert.Equal(204, result.StatusCode);
        Assert.Null(result.Body);
    }

    [UnitFact]
    public async Task GivenNoPayload_WhenSent_ThenTheRequestHasNoBody()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK, """{"value":"answered"}""");

        // Act
        await Client(handler).SendAsync<Answer>(HttpMethod.Get, "api/about", null, "about",
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(handler.RequestBodies[0]);
    }

    [UnitTheory]
    [InlineData(HttpStatusCode.InternalServerError, HeimdallFailure.Unavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HeimdallFailure.Unavailable)]
    [InlineData(HttpStatusCode.Found, HeimdallFailure.UnexpectedResponse)]
    [InlineData(HttpStatusCode.TemporaryRedirect, HeimdallFailure.UnexpectedResponse)]
    [InlineData(HttpStatusCode.Continue, HeimdallFailure.UnexpectedResponse)]
    public async Task GivenAnAnswerOutsideHeimdallsContract_WhenSent_ThenItFailsClosed(
        HttpStatusCode code, HeimdallFailure expected)
    {
        // Arrange
        var handler = new StubHandler(code, """{"value":"answered"}""");

        // Act
        var result = await Send(handler);

        // Assert
        Assert.False(result.Answered);
        Assert.Equal(expected, result.Failure);
        Assert.Equal(0, result.StatusCode);
        Assert.Null(result.Body);
    }

    [UnitTheory]
    [MemberData(nameof(TransportFailures))]
    public async Task GivenHeimdallUnreachable_WhenSent_ThenItIsUnavailable(Exception failure)
    {
        // Arrange
        var handler = StubHandler.Throwing(failure);

        // Act
        var result = await Send(handler);

        // Assert
        Assert.Equal(HeimdallFailure.Unavailable, result.Failure);
    }

    [UnitFact]
    public async Task GivenABodyLargerThanTheBound_WhenSent_ThenItIsAnUnexpectedResponse()
    {
        // Arrange
        var oversized = $$"""{"value":"{{new string('x', (int)HeimdallOptions.MaximumResponseBytes)}}"}""";
        var handler = new StubHandler(HttpStatusCode.OK, oversized);

        // Act
        var result = await Send(handler);

        // Assert
        Assert.Equal(HeimdallFailure.UnexpectedResponse, result.Failure);
    }

    [UnitFact]
    public async Task GivenABodyThatIsNotTheExpectedJson_WhenSent_ThenItIsAnUnexpectedResponse()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK, "<html>a proxy's error page</html>");

        // Act
        var result = await Send(handler);

        // Assert
        Assert.Equal(HeimdallFailure.UnexpectedResponse, result.Failure);
    }

    [UnitFact]
    public async Task GivenABodyThatBreaksOffWhileRead_WhenSent_ThenItIsUnavailable()
    {
        // Arrange
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new BrokenStream())
        }));

        // Act
        var result = await Send(handler);

        // Assert
        Assert.Equal(HeimdallFailure.Unavailable, result.Failure);
    }

    [UnitFact]
    public async Task GivenAFailedCall_WhenItIsLogged_ThenTheLogHasTheOperationButNeitherBody()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.InternalServerError, $$"""{"echo":"{{SecretInBody}}"}""");

        // Act
        await Send(handler);

        // Assert
        var entry = Assert.Single(_logs.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("login", entry.Message);
        Assert.DoesNotContain(SecretInBody, entry.Message);
    }

    [UnitFact]
    public void GivenAFailedResult_WhenMadeWithoutAFailure_ThenItIsRefused()
    {
        // Arrange
        var failure = HeimdallFailure.None;

        // Act
        var making = () => HeimdallResult<Answer>.Failed(failure);

        // Assert
        Assert.Throws<ArgumentException>(making);
    }

    private sealed class BrokenStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("The connection was reset.");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
