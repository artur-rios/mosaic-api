using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>
///     A calendar provider for the pass-through's functional tests (UC-43, Testing Specification §7.2), on a real port of
///     127.0.0.1: its feed, one too large, one too slow, redirects, an error status. The tests' server reaches it as its
///     end-to-end test host (<c>MOSAIC_CALENDAR_FEED_TEST_HOSTS=127.0.0.1</c> in the E2E environment); by the name
///     <c>localhost</c>, which is not a test host, it is a loopback address the pass-through refuses.
/// </summary>
/// <remarks>One provider serves a test class (its class fixture); <see cref="Reset" /> starts each test's count afresh.</remarks>
public sealed class FakeCalendarFeed : IAsyncLifetime
{
    public const string Feed =
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Mosaic//Functional tests//EN\r\nBEGIN:VEVENT\r\n" +
        "UID:standup@calendar.test\r\nDTSTAMP:20261201T090000Z\r\nDTSTART:20261210T090000Z\r\n" +
        "DTEND:20261210T091500Z\r\nSUMMARY:Stand-up\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    private WebApplication? _app;

    public Uri BaseUrl { get; private set; } = new("http://127.0.0.1/");

    /// <summary>How many requests reached the provider.</summary>
    public int Requests => _requests;

    private int _requests;

    /// <summary>The address of <paramref name="path" /> by 127.0.0.1, the test host.</summary>
    public string At(string path) => new Uri(BaseUrl, path).AbsoluteUri;

    /// <summary>The address of <paramref name="path" /> by <c>localhost</c>: a loopback name, not a test host.</summary>
    public string AtLocalhost(string path) => new UriBuilder(new Uri(BaseUrl, path)) { Host = "localhost" }.Uri.AbsoluteUri;

    /// <summary>Forgets the requests counted so far.</summary>
    public void Reset() => Interlocked.Exchange(ref _requests, 0);

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        var app = _app = builder.Build();
        app.Use(async (context, next) =>
        {
            Interlocked.Increment(ref _requests);
            await next(context);
        });
        app.MapGet("/basic.ics", () => Results.Text(Feed, "text/calendar"));
        app.MapGet("/large.ics", () => Results.Text(Feed + new string('x', 4096), "text/calendar"));
        app.MapGet("/slow.ics", async (HttpContext context) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), context.RequestAborted);

            return Results.Text(Feed, "text/calendar");
        });
        app.MapGet("/missing.ics", () => Results.NotFound());
        app.MapGet("/redirect/{count:int}", (int count) =>
            Results.Redirect(count <= 1 ? "/basic.ics" : $"/redirect/{count - 1}"));
        app.MapGet("/to-localhost", () => Results.Redirect(AtLocalhost("basic.ics")));

        await app.StartAsync();
        BaseUrl = new Uri(app.Urls.First() + "/");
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
