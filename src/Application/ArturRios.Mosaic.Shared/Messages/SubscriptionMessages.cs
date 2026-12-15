namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The messages of <c>GET /api/subscription</c> and <c>POST /api/subscription/checkout</c>.</summary>
public static class SubscriptionMessages
{
    public const string SubscriptionRead = "The subscription was read.";
    public const string AgentDeviceRefused = "An agent device cannot read the subscription.";

    public const string CheckoutStarted = "The checkout was started.";
    public const string PaymentsDisabled = "This server takes no payments.";
    public const string AgentDeviceCannotSubscribe = "An agent device cannot subscribe.";
    public const string PlanInvalid = "The plan or the period is not one this server sells.";
    public const string SubscriptionLive = "The account already has a plan: change the plan instead.";
    public const string CheckoutUnavailable = "Paddle cannot be reached now: try again later.";
}
