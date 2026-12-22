using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="BillingEventMessages" /> message answers with.</summary>
public static class BillingEventMessageMap
{
    public static IReadOnlyDictionary<string, int> Statuses { get; } = new Dictionary<string, int>
    {
        [BillingEventMessages.Recorded] = HttpStatusCodes.Ok,
        [BillingEventMessages.AlreadyRecorded] = HttpStatusCodes.Ok,
        [BillingEventMessages.Ignored] = HttpStatusCodes.Ok,
        [BillingEventMessages.SignatureRejected] = HttpStatusCodes.Unauthorized,
        [BillingEventMessages.Malformed] = HttpStatusCodes.BadRequest,
        [BillingEventMessages.NotRecorded] = HttpStatusCodes.ServiceUnavailable
    };
}
