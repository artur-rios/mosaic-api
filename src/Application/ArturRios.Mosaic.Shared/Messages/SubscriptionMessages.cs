namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>
///     The messages of <c>/api/subscription</c>: reading it, a checkout (UC-72), changing the plan (UC-73) and the payment
///     provider's customer area (UC-74).
/// </summary>
public static class SubscriptionMessages
{
    public const string SubscriptionRead = "The subscription was read.";
    public const string AgentDeviceRefused = "An agent device cannot read the subscription.";

    public const string CheckoutStarted = "The checkout was started.";
    public const string PaymentsDisabled = "This server takes no payments.";
    public const string AgentDeviceCannotSubscribe = "An agent device cannot subscribe.";
    public const string PlanInvalid = "The plan or the period is not one this server sells.";
    public const string SubscriptionLive = "The account already has a plan: change the plan instead.";
    public const string BillingUnavailable = "Payments cannot be reached now. Nothing changed. Try again later.";

    public const string PlanChangePreviewed = "The change of plan was previewed.";
    public const string PlanChanging = "The plan is changing: the payment is confirmed shortly.";
    public const string PlanChangeScheduled = "The change of plan is scheduled for the renewal.";
    public const string PlanKept = "The plan is kept: no change is scheduled.";
    public const string AgentDeviceCannotChangePlan = "An agent device cannot change the plan.";
    public const string NoPaidSubscription = "The account has no paid subscription to change: subscribe instead.";
    public const string GrantNotChangeable = "A granted plan is changed by the server's owner.";
    public const string SubscriptionPastDue = "A payment is being retried: change the plan once it is paid.";
    public const string SubscriptionUnpaid =
        "The subscription is suspended for a payment overdue: pay it in the customer area first.";
    public const string SubscriptionCancelled =
        "The subscription is cancelled: it ends at the end of the period paid, and its plan cannot change.";
    public const string ChangeAlreadyScheduled = "A change of plan is already scheduled: keep your plan first.";
    public const string PlanUnchanged = "That is already the plan and period.";
    public const string DataTooLarge = "The stored data does not fit the smaller plan: delete some first.";
    public const string ChangeRefused =
        "The payment was declined, or the subscription cannot change now. Nothing changed.";

    public const string PortalOpened = "The customer area's session was created.";
    public const string AgentDeviceCannotManageBilling = "An agent device cannot manage billing.";
    public const string NoPaidSubscriptionToManage = "The account has no paid subscription to manage.";
}
