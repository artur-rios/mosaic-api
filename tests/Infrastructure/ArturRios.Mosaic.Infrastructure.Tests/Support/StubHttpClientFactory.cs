namespace ArturRios.Mosaic.Infrastructure.Tests.Support;

/// <summary>An <see cref="IHttpClientFactory" /> whose every client sends through one handler, and counts the clients.</summary>
public sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public List<string> Names { get; } = [];

    public HttpClient CreateClient(string name)
    {
        Names.Add(name);

        return new HttpClient(handler, disposeHandler: false);
    }
}
