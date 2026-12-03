using System.Net;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>A stand-in for Paddle's API: answers every request with one status, and counts them.</summary>
public sealed class StubHandler(HttpStatusCode status) : HttpMessageHandler
{
    private int _requests;

    public int Requests => _requests;

    public string? LastAuthorization { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requests);
        LastAuthorization = request.Headers.Authorization?.ToString();

        return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("""{"data":[]}""") });
    }
}
