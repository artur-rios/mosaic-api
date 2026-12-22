using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using ArturRios.Mosaic.Infrastructure.Http;
using ArturRios.Mosaic.Shared.Calendar;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.CalendarFeeds;

/// <summary>
///     <see cref="ICalendarFeedFetcher" /> over its own HTTP client (<see cref="HttpClientName" />): a GET of the address,
///     following at most <see cref="CalendarFeedOptions.MaxRedirects" /> redirects to <c>http</c> or <c>https</c>
///     addresses, each connection made only to a checked public address (<see cref="PublicAddressConnector" />), the
///     answer read up to <see cref="CalendarFeedOptions.MaxBytes" />, the whole within
///     <see cref="CalendarFeedOptions.Timeout" /> (UC-43 AF-02, AF-04; FR-CA-11).
/// </summary>
/// <remarks>
///     The client sends no cookie, no credential and goes through no proxy, which would connect for it unchecked. The feed
///     is held in memory only while it is answered, and neither it nor its address is logged (NFR-10): the log says how
///     the fetch ended and how long it took, and the client's own request logging is removed.
/// </remarks>
public sealed class CalendarFeedFetcher(
    IHttpClientFactory clients,
    CalendarFeedOptions options,
    ILogger<CalendarFeedFetcher> logger) : ICalendarFeedFetcher
{
    /// <summary>The name of the <see cref="HttpClient" /> that reaches calendar providers.</summary>
    public const string HttpClientName = "calendar-feed";

    public async Task<CalendarFeedResult> FetchAsync(Uri address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);

        var started = Stopwatch.GetTimestamp();
        var result = await FetchWithinBoundsAsync(address, cancellationToken);

        logger.LogInformation("Fetched a calendar feed for the web version: {Outcome} after {Milliseconds} ms",
            result.Outcome, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);

        return result;
    }

    private async Task<CalendarFeedResult> FetchWithinBoundsAsync(Uri address, CancellationToken cancellationToken)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(options.Timeout);

        var client = clients.CreateClient(HttpClientName);
        var current = address;

        try
        {
            for (var redirects = 0; ; redirects++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/calendar"));
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.1));

                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, bounded.Token);

                if (IsRedirect(response.StatusCode))
                {
                    if (redirects == CalendarFeedOptions.MaxRedirects)
                    {
                        return new CalendarFeedResult(CalendarFeedOutcome.TooManyRedirects);
                    }

                    if (NextAddress(current, response.Headers.Location) is not { } next)
                    {
                        return new CalendarFeedResult(CalendarFeedOutcome.Unreachable);
                    }

                    current = next;

                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    return CalendarFeedResult.ErrorStatus((int)response.StatusCode);
                }

                var content = await BoundedContent.ReadAsync(response.Content, options.MaxBytes, bounded.Token);

                return content is null
                    ? new CalendarFeedResult(CalendarFeedOutcome.TooLarge)
                    : CalendarFeedResult.Fetched(content);
            }
        }
        catch (OperationCanceledException) when (bounded.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return new CalendarFeedResult(CalendarFeedOutcome.TooSlow);
        }
        catch (HttpRequestException exception) when (Refused(exception))
        {
            return new CalendarFeedResult(CalendarFeedOutcome.AddressNotPublic);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return new CalendarFeedResult(CalendarFeedOutcome.Unreachable);
        }
    }

    private static bool IsRedirect(HttpStatusCode status) => status is HttpStatusCode.MovedPermanently
        or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect
        or HttpStatusCode.PermanentRedirect;

    /// <summary>Where a redirect leads from <paramref name="current" />: an <c>http</c> or <c>https</c> address, or null.</summary>
    private static Uri? NextAddress(Uri current, Uri? location)
    {
        if (location is null)
        {
            return null;
        }

        var next = location.IsAbsoluteUri ? location : new Uri(current, location);

        if (next.Scheme is not ("http" or "https") || next.Host.Length == 0)
        {
            return null;
        }

        return next.Fragment.Length == 0 ? next : new UriBuilder(next) { Fragment = string.Empty }.Uri;
    }

    private static bool Refused(Exception exception)
    {
        for (var current = exception.InnerException; current is not null; current = current.InnerException)
        {
            if (current is AddressNotPublicException)
            {
                return true;
            }
        }

        return false;
    }
}
