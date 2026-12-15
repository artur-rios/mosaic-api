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
        [IdentityMessages.TooManyAttempts] = HttpStatusCodes.TooManyRequests,
        [SubscriptionMessages.PlanChangePreviewed] = HttpStatusCodes.Ok,
        [SubscriptionMessages.PlanChanging] = HttpStatusCodes.Ok,
        [SubscriptionMessages.PlanChangeScheduled] = HttpStatusCodes.Ok,
        [SubscriptionMessages.PlanKept] = HttpStatusCodes.Ok,
        [SubscriptionMessages.AgentDeviceCannotChangePlan] = HttpStatusCodes.Forbidden,
        [SubscriptionMessages.NoPaidSubscription] = HttpStatusCodes.Conflict,
        [SubscriptionMessages.GrantNotChangeable] = HttpStatusCodes.Conflict,
        [SubscriptionMessages.SubscriptionPastDue] = HttpStatusCodes.Conflict,
        [SubscriptionMessages.SubscriptionCancelled] = HttpStatusCodes.Conflict,
        [SubscriptionMessages.ChangeAlreadyScheduled] = HttpStatusCodes.Conflict,
        [SubscriptionMessages.PlanUnchanged] = HttpStatusCodes.Conflict,
        [SubscriptionMessages.DataTooLarge] = HttpStatusCodes.Conflict,
        [SubscriptionMessages.PaymentDeclined] = ItemMessageMap.PaymentRequired,
        [SubscriptionMessages.PlanChangeUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [SubscriptionMessages.RenewalInProgress] = HttpStatusCodes.Conflict,
        [SubscriptionMessages.PortalOpened] = HttpStatusCodes.Ok,
        [SubscriptionMessages.AgentDeviceCannotManageBilling] = HttpStatusCodes.Forbidden,
        [SubscriptionMessages.NoPaidSubscriptionToManage] = HttpStatusCodes.Conflict,
        [SubscriptionMessages.PortalUnavailable] = HttpStatusCodes.ServiceUnavailable
    };
}
