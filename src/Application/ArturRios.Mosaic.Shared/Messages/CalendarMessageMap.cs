using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="CalendarMessages" /> message answers with.</summary>
/// <remarks>
///     A feed the pass-through could not fetch is the calendar provider's failure, not the caller's: 502, or 504 when it was
///     too slow, as a gateway answers, each with <c>data.reason</c> saying why. The app tells those from a reverse proxy's
///     own 502 or 504, which says Mosaic's server is down, by that reason.
/// </remarks>
public static class CalendarMessageMap
{
    public static IReadOnlyDictionary<string, int> Statuses { get; } = new Dictionary<string, int>
    {
        [CalendarMessages.FeedFetched] = HttpStatusCodes.Ok,
        [CalendarMessages.AgentDeviceCannotFetch] = HttpStatusCodes.Forbidden,
        [CalendarMessages.AddressInvalid] = HttpStatusCodes.BadRequest,
        // The request is well formed, and the server will not carry it out (UC-43 AF-02).
        [CalendarMessages.AddressNotPublic] = HttpStatusCodes.UnprocessableEntity,
        [CalendarMessages.FeedUnreachable] = HttpStatusCodes.BadGateway,
        [CalendarMessages.FeedErrorStatus] = HttpStatusCodes.BadGateway,
        [CalendarMessages.TooManyRedirects] = HttpStatusCodes.BadGateway,
        [CalendarMessages.FeedTooLarge] = HttpStatusCodes.BadGateway,
        [CalendarMessages.FeedTooSlow] = HttpStatusCodes.GatewayTimeout,
        [IdentityMessages.TooManyAttempts] = HttpStatusCodes.TooManyRequests
    };
}
