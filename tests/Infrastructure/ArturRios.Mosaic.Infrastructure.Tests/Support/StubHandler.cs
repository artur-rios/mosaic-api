using System.Net;

namespace ArturRios.Mosaic.Infrastructure.Tests.Support;

/// <summary>An <see cref="HttpMessageHandler" /> that answers with a function, and remembers the requests.</summary>
public sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
    : HttpMessageHandler
{
    public StubHandler(HttpStatusCode status, string? body = null)
        : this((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = body is null ? new ByteArrayContent([]) : new StringContent(body, System.Text.Encoding.UTF8, "application/json")
        }))
    {
    }

    public List<HttpRequestMessage> Requests { get; } = [];

    public List<string?> RequestBodies { get; } = [];

    public static StubHandler Throwing(Exception exception) => new((_, _) => throw exception);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Requests.Add(request);
        RequestBodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));

        return await answer(request, cancellationToken);
    }
}
