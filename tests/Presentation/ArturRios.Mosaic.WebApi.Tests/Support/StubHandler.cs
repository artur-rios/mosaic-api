using System.Collections.Concurrent;
using System.Net;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>
///     A stand-in for Paddle's API: answers every request with <see cref="Status" /> and <see cref="Body" />, and counts
///     them and remembers which they were, and the last one's body.
/// </summary>
public sealed class StubHandler(HttpStatusCode status, string body = """{"data":[]}""") : HttpMessageHandler
{
    private int _requests;

    public int Requests => _requests;

    public HttpStatusCode Status { get; set; } = status;

    public string Body { get; set; } = body;

    public string? LastAuthorization { get; private set; }

    /// <summary>The body of the last request, as sent; null for one without.</summary>
    public string? LastBody { get; private set; }

    /// <summary>Each request as <c>METHOD /path</c>, in the order they came.</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>Each request as <c>METHOD /path</c> with its body, in the order they came.</summary>
    public ConcurrentQueue<(string Call, string? Body)> Sent { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requests);
        LastAuthorization = request.Headers.Authorization?.ToString();
        LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Calls.Enqueue($"{request.Method} {request.RequestUri!.AbsolutePath}");
        Sent.Enqueue(($"{request.Method} {request.RequestUri!.AbsolutePath}", LastBody));

        return new HttpResponseMessage(Status) { Content = new StringContent(Body) };
    }
}
