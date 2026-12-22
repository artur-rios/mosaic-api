namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The messages of the calendar endpoint (System Requirements Document §5.6), in Mosaic's words.</summary>
public static class CalendarMessages
{
    // UC-43: the web version's calendar pass-through (FR-CA-11).
    public const string FeedFetched = "Here is the calendar's feed.";
    public const string AgentDeviceCannotFetch = "An agent device cannot use the calendar. Use a full device.";
    public const string AddressInvalid = "A calendar's address is an http or https address.";
    public const string AddressNotPublic =
        "The server does not fetch calendars from a private or local network: use the calendar's public address.";
    public const string FeedUnreachable = "The calendar's server could not be reached.";
    public const string FeedErrorStatus = "The calendar's server answered with an error.";
    public const string TooManyRedirects = "The calendar's address redirected more than 3 times.";
    public const string FeedTooLarge = "The calendar is larger than the server fetches.";
    public const string FeedTooSlow = "The calendar's server took too long to answer.";
}
