using System.Text.Json.Serialization;
using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     A feed fetched through the pass-through (UC-43): its bytes, which the endpoint answers as the body; or, when it was
///     not fetched, why (<c>reason</c>, one of <c>CalendarFeedReasons</c>) and, for an error status, which one. Nothing of
///     it is logged or kept (NFR-10).
/// </summary>
public class CalendarFeedQueryOutput : QueryOutput
{
    /// <summary>Why the feed was not answered; null when it was.</summary>
    public string? Reason { get; init; }

    /// <summary>The status the calendar's server answered, for <c>error-status</c>; null otherwise.</summary>
    public int? Status { get; init; }

    /// <summary>The feed's bytes, which the endpoint answers as its body.</summary>
    [JsonIgnore]
    public byte[]? Content { get; init; }
}
