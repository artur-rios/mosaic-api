using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="AccountMessages" /> message answers with.</summary>
public static class AccountMessageMap
{
    public static IReadOnlyDictionary<string, int> Statuses { get; } = new Dictionary<string, int>
    {
        [AccountMessages.AccountRead] = HttpStatusCodes.Ok,
        [AccountMessages.AgentDeviceRefused] = HttpStatusCodes.Forbidden,
        [AccountMessages.AccountNotFound] = HttpStatusCodes.NotFound
    };
}
