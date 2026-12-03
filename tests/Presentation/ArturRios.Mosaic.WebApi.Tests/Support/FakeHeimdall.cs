using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>
///     A stand-in for Heimdall on a real local port, since the server reaches Heimdall over HTTP: it answers the
///     readiness probe with whatever status a test sets.
/// </summary>
public sealed class FakeHeimdall : IAsyncDisposable
{
    private WebApplication? _app;

    public int ReadinessStatus { get; set; } = StatusCodes.Status200OK;

    public Uri BaseUrl { get; private set; } = new("http://127.0.0.1/");

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        _app = builder.Build();
        _app.MapGet("/healthcheck/ready", () => Results.StatusCode(ReadinessStatus));

        await _app.StartAsync();

        BaseUrl = new Uri(_app.Urls.First() + "/");
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
