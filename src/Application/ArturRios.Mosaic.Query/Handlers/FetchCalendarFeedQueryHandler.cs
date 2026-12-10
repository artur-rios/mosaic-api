using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Calendar;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Output;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Fetches a subscribed calendar's feed for the web version (UC-43 step 3, FR-CA-11), which cannot fetch it itself, and
///     answers it as it came, keeping nothing of it.
/// </summary>
/// <remarks>
///     <para>
///         The calendar is a full device's (§7): an agent device is refused before anything else. An address that is not
///         an absolute <c>http</c> or <c>https</c> one is refused (AF-01); then each fetch spends one of the account's
///         <c>MOSAIC_RATE_LIMIT_CALENDAR_FEED_*</c> budget, from any of its devices, so the server cannot be used to
///         hammer a calendar provider or another site. The fetch itself reaches the public internet only (AF-02),
///         follows at most three redirects, and is bounded in size and time (AF-04): see <see cref="ICalendarFeedFetcher" />.
///     </para>
///     <para>Neither the address nor the feed is logged or kept (NFR-10); the log says only how the fetch ended.</para>
/// </remarks>
public class FetchCalendarFeedQueryHandler(
    ICalendarFeedFetcher fetcher,
    ITargetRateLimiter limiter,
    ILogger<FetchCalendarFeedQueryHandler> logger)
    : IQueryHandlerAsync<FetchCalendarFeedQuery, CalendarFeedQueryOutput>
{
    /// <summary>The longest address taken: far more than any calendar provider's private address needs.</summary>
    public const int MaximumAddressLength = 4096;

    public async Task<DataOutput<CalendarFeedQueryOutput?>> HandleAsync(FetchCalendarFeedQuery query,
        CancellationToken cancellationToken = default)
    {
        if (query.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("calendar-feed");

            return DataOutput<CalendarFeedQueryOutput?>.New.WithError(CalendarMessages.AgentDeviceCannotFetch);
        }

        if (AddressOf(query.Address) is not { } address)
        {
            MosaicMetrics.CalendarFeed(CalendarFeedReasons.AddressInvalid);

            return Failure(CalendarMessages.AddressInvalid, CalendarFeedReasons.AddressInvalid);
        }

        if (!limiter.TryAcquire(RateLimitScopes.CalendarFeed, query.AccountId.ToString()))
        {
            MosaicMetrics.CalendarFeed("rate-limited");
            logger.LogWarning("Refused a calendar feed: the account spent its budget");

            return RateLimitedOutput.Refuse<CalendarFeedQueryOutput?>(IdentityMessages.TooManyAttempts,
                limiter.WindowOf(RateLimitScopes.CalendarFeed));
        }

        var result = await fetcher.FetchAsync(address, cancellationToken);

        if (result.Outcome == CalendarFeedOutcome.Fetched)
        {
            MosaicMetrics.CalendarFeed("fetched");

            return DataOutput<CalendarFeedQueryOutput?>.New
                .WithData(new CalendarFeedQueryOutput { Content = result.Content })
                .WithMessage(CalendarMessages.FeedFetched);
        }

        var (message, reason) = result.Outcome switch
        {
            CalendarFeedOutcome.AddressNotPublic => (CalendarMessages.AddressNotPublic, CalendarFeedReasons.AddressNotPublic),
            CalendarFeedOutcome.ErrorStatus => (CalendarMessages.FeedErrorStatus, CalendarFeedReasons.ErrorStatus),
            CalendarFeedOutcome.TooManyRedirects => (CalendarMessages.TooManyRedirects, CalendarFeedReasons.TooManyRedirects),
            CalendarFeedOutcome.TooLarge => (CalendarMessages.FeedTooLarge, CalendarFeedReasons.TooLarge),
            CalendarFeedOutcome.TooSlow => (CalendarMessages.FeedTooSlow, CalendarFeedReasons.TooSlow),
            _ => (CalendarMessages.FeedUnreachable, CalendarFeedReasons.Unreachable)
        };
        MosaicMetrics.CalendarFeed(reason);

        return Failure(message, reason, result.Status);
    }

    /// <summary>The address <paramref name="given" /> is, trimmed: absolute, <c>http</c> or <c>https</c>, with a host; else null.</summary>
    private static Uri? AddressOf(string? given)
    {
        var trimmed = given?.Trim();

        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaximumAddressLength
                                         || !Uri.TryCreate(trimmed, UriKind.Absolute, out var address))
        {
            return null;
        }

        return address.Scheme is "http" or "https" && address.Host.Length > 0 ? address : null;
    }

    private static DataOutput<CalendarFeedQueryOutput?> Failure(string message, string reason, int? status = null) =>
        DataOutput<CalendarFeedQueryOutput?>.New
            .WithData(new CalendarFeedQueryOutput { Reason = reason, Status = status })
            .WithError(message);
}
