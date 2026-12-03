namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The messages of <c>POST /api/paddle/notifications</c>. None of them says anything about the body.</summary>
public static class PaddleNotificationMessages
{
    public const string Recorded = "The notification was recorded.";
    public const string AlreadyRecorded = "The notification was already recorded.";
    public const string SignatureRejected = "The notification's signature could not be verified.";
    public const string Malformed = "The notification could not be read.";
    public const string NotRecorded = "The notification could not be recorded; send it again later.";
}
