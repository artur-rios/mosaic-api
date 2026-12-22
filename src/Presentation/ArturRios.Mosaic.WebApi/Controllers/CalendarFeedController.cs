using System.Globalization;
using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The calendar endpoint (System Requirements Document §5.6): the web version's pass-through to the calendars it
///     subscribes to (UC-43, FR-CA-11), which a browser cannot fetch itself. The installed apps and the CLI fetch their
///     subscriptions directly, never through it.
/// </summary>
/// <remarks>
///     The pass-through sees a feed in transit and stores nothing of it (the Vision Document's one stated exception to the
///     server seeing no plaintext): neither the address nor the feed is logged or kept (NFR-10), and the answer is never
///     stored by a cache.
/// </remarks>
[Route("api/calendar-feed")]
public class CalendarFeedController(QueryMediator queries) : Controller
{
    /// <summary>The largest body accepted: an address, which is far shorter.</summary>
    public const int MaximumBodyBytes = 16 * 1024;

    /// <summary>
    ///     <c>POST /api/calendar-feed</c> with <c>{ address }</c> (UC-43 step 3, FR-CA-11): the feed at the address, as its
    ///     server answered it, the body of a 200 as <c>text/calendar</c>. Refused with the API's envelope, a failure saying
    ///     why in <c>data.reason</c>: 400 <c>address-invalid</c> for an address that is not an absolute <c>http</c> or
    ///     <c>https</c> one (AF-01); 401 without a valid access token; 403 for an agent device (§7); 422
    ///     <c>address-not-public</c> when the address, or a redirect's, resolves to a private or local network (AF-02); 429
    ///     with <c>Retry-After</c> past the account's budget; 502 <c>unreachable</c>, <c>error-status</c> (with
    ///     <c>data.status</c>, the calendar server's), <c>too-many-redirects</c> (more than 3) or <c>too-large</c>
    ///     (<c>MOSAIC_CALENDAR_FEED_MAX_BYTES</c>, AF-04); 504 <c>too-slow</c>
    ///     (<c>MOSAIC_CALENDAR_FEED_TIMEOUT_SECONDS</c>, AF-04); 413 for a body over its limit.
    /// </summary>
    [HttpPost]
    [Route("")]
    [RequestSizeLimit(MaximumBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(FileContentResult))]
    [ProducesResponseType<DataOutput<CalendarFeedQueryOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<CalendarFeedQueryOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<CalendarFeedQueryOutput>>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<DataOutput<CalendarFeedQueryOutput>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<CalendarFeedQueryOutput>>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<DataOutput<CalendarFeedQueryOutput>>(StatusCodes.Status504GatewayTimeout)]
    public async Task<IActionResult> Fetch([FromBody] FetchCalendarFeedQuery? query)
    {
        if (Request.ContentLength > MaximumBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));
        }

        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        query ??= new FetchCalendarFeedQuery();
        query.AccountId = device.AccountId;
        query.DeviceKind = device.Kind;

        var output = await queries.ExecuteQueryAsync<FetchCalendarFeedQuery, CalendarFeedQueryOutput>(query,
            HttpContext.RequestAborted);

        if (output.Success && output.Data?.Content is { } content)
        {
            return File(content, "text/calendar; charset=utf-8");
        }

        if (output is IRateLimitedOutput limited)
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(limited.RetryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        return output.ToActionResult(statusMap: CalendarMessageMap.Statuses).Result!;
    }
}
