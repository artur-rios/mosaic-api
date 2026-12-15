using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="SubscriptionMessages" /> message answers with.</summary>
public static class SubscriptionMessageMap
{
    public static IReadOnlyDictionary<string, int> Statuses { get; } = new Dictionary<string, int>
    {
        [SubscriptionMessages.SubscriptionRead] = HttpStatusCodes.Ok,
        [SubscriptionMessages.AgentDeviceRefused] = HttpStatusCodes.Forbidden,
        [AccountMessages.AccountNotFound] = HttpStatusCodes.NotFound
    };
}
