using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="PaddleNotificationMessages" /> message answers with.</summary>
public static class PaddleNotificationMessageMap
{
    public static IReadOnlyDictionary<string, int> Statuses { get; } = new Dictionary<string, int>
    {
        [PaddleNotificationMessages.Recorded] = HttpStatusCodes.Ok,
        [PaddleNotificationMessages.AlreadyRecorded] = HttpStatusCodes.Ok,
        [PaddleNotificationMessages.SignatureRejected] = HttpStatusCodes.Unauthorized,
        [PaddleNotificationMessages.Malformed] = HttpStatusCodes.BadRequest,
        [PaddleNotificationMessages.NotRecorded] = HttpStatusCodes.ServiceUnavailable
    };
}
