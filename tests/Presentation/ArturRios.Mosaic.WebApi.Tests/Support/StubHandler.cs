using System.Collections.Concurrent;
using System.Net;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>
///     A stand-in for Paddle's API: answers every request with <see cref="Status" /> and <see cref="Body" />, and counts
///     them and remembers which they were.
/// </summary>
public sealed class StubHandler(HttpStatusCode status, string body = """{"data":[]}""") : HttpMessageHandler
{
    private int _requests;

    public int Requests => _requests;

    public HttpStatusCode Status { get; set; } = status;

    public string Body { get; set; } = body;

    public string? LastAuthorization { get; private set; }

    /// <summary>Each request as <c>METHOD /path</c>, in the order they came.</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requests);
        LastAuthorization = request.Headers.Authorization?.ToString();
        Calls.Enqueue($"{request.Method} {request.RequestUri!.AbsolutePath}");

        return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body) });
    }
}
