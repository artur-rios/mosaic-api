using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     A subscribed calendar's feed, fetched for the web version (UC-43 step 3, FR-CA-11): <c>POST /api/calendar-feed</c>
///     with <c>{ address }</c>. The calling device's account and kind come from its access token, which the controller sets
///     and never binds from the request. The address is never logged (NFR-10).
/// </summary>
public class FetchCalendarFeedQuery : BaseQuery
{
    /// <summary>The calling device's account, whose budget the fetch spends.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device's kind: an agent device may not use the calendar (§7).</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>The calendar's private address: an absolute <c>http</c> or <c>https</c> address.</summary>
    public string? Address { get; set; }
}
