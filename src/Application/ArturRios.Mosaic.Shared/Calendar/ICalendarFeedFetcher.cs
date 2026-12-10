namespace ArturRios.Mosaic.Shared.Calendar;

/// <summary>
///     Fetches a subscribed calendar's feed for the web version (UC-43 step 3, FR-CA-11): the server's pass-through, which
///     reaches only the public internet, follows at most three redirects, bounds each fetch's size and time, and keeps
///     nothing of the feed. Neither the address nor the feed is ever logged (NFR-10).
/// </summary>
public interface ICalendarFeedFetcher
{
    /// <summary>Fetches the feed at <paramref name="address" />, an absolute <c>http</c> or <c>https</c> address.</summary>
    Task<CalendarFeedResult> FetchAsync(Uri address, CancellationToken cancellationToken);
}

/// <summary>How fetching a feed ended.</summary>
public enum CalendarFeedOutcome
{
    /// <summary>The feed answered, within the bounds: its bytes are the result's content.</summary>
    Fetched,

    /// <summary>The address, or a redirect's, resolves to a private or local network (UC-43 AF-02).</summary>
    AddressNotPublic,

    /// <summary>No answer: the host is unknown, the connection was refused or broke, or a redirect led nowhere usable.</summary>
    Unreachable,

    /// <summary>The feed's server answered with an error status, or another that is neither a success nor a redirect.</summary>
    ErrorStatus,

    /// <summary>The address redirected more than three times.</summary>
    TooManyRedirects,

    /// <summary>The feed is larger than <c>MOSAIC_CALENDAR_FEED_MAX_BYTES</c> (UC-43 AF-04).</summary>
    TooLarge,

    /// <summary>The feed did not arrive whole within <c>MOSAIC_CALENDAR_FEED_TIMEOUT_SECONDS</c> (UC-43 AF-04).</summary>
    TooSlow
}

/// <summary>What fetching a feed answered: how it ended, the feed's bytes when fetched, the status of an error status.</summary>
public sealed record CalendarFeedResult(CalendarFeedOutcome Outcome, byte[]? Content = null, int? Status = null)
{
    public static CalendarFeedResult Fetched(byte[] content) => new(CalendarFeedOutcome.Fetched, content);

    public static CalendarFeedResult ErrorStatus(int status) => new(CalendarFeedOutcome.ErrorStatus, Status: status);
}

/// <summary>
///     Why the pass-through did not answer a feed, as its refusals say it in <c>data.reason</c>, so the app tells the User
///     why in its own words (UC-43 AF-01 to AF-04) and tells a refusal of the feed from Mosaic's server being down.
/// </summary>
public static class CalendarFeedReasons
{
    public const string AddressInvalid = "address-invalid";
    public const string AddressNotPublic = "address-not-public";
    public const string Unreachable = "unreachable";
    public const string ErrorStatus = "error-status";
    public const string TooManyRedirects = "too-many-redirects";
    public const string TooLarge = "too-large";
    public const string TooSlow = "too-slow";
}
