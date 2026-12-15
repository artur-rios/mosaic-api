using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="SubscriptionMessages" /> message answers with.</summary>
public static class SubscriptionMessageMap
{
    public static IReadOnlyDictionary<string, int> Statuses { get; } = new Dictionary<string, int>
    {
        [SubscriptionMessages.SubscriptionRead] = HttpStatusCodes.Ok,
        [SubscriptionMessages.AgentDeviceRefused] = HttpStatusCodes.Forbidden,
        [AccountMessages.AccountNotFound] = HttpStatusCodes.NotFound,
        [SubscriptionMessages.CheckoutStarted] = HttpStatusCodes.Ok,
        [SubscriptionMessages.PaymentsDisabled] = HttpStatusCodes.NotFound,
        [SubscriptionMessages.AgentDeviceCannotSubscribe] = HttpStatusCodes.Forbidden,
        [SubscriptionMessages.PlanInvalid] = HttpStatusCodes.BadRequest,
        [SubscriptionMessages.SubscriptionLive] = HttpStatusCodes.Conflict,
        [SubscriptionMessages.CheckoutUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [IdentityMessages.TooManyAttempts] = HttpStatusCodes.TooManyRequests
    };
}
