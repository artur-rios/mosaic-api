namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The messages of <c>POST /api/billing/events</c>. None of them says anything about the body.</summary>
public static class BillingEventMessages
{
    public const string Recorded = "The event was recorded.";
    public const string AlreadyRecorded = "The event was already recorded.";
    public const string Ignored = "The event is not one this server takes up.";
    public const string SignatureRejected = "The event's signature could not be verified.";
    public const string Malformed = "The event could not be read.";
    public const string NotRecorded = "The event could not be recorded; send it again later.";
}
