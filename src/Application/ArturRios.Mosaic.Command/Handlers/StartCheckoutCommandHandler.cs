using ArturRios.Billing;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Starts a checkout for a plan and a period (UC-72 step 2, FR-BL-03): the payment provider creates a checkout of the
///     plan's price, carrying the account's public identifier as its signed reference and, when Heimdall verified it, the
///     account's email, and the app opens its page.
/// </summary>
/// <remarks>
///     <para>
///         With payments off there is nothing to sell: the endpoint does not exist. Only a full device subscribes (§7). An
///         account whose subscription is live (active, past due, cancelled until the provider ends it, or a grant) is
///         refused (AF-04): it changes the plan instead (UC-73). One suspended for a payment overdue pays it in the
///         customer area instead. An ended one subscribes again (UC-76 AF-01).
///     </para>
///     <para>
///         Each checkout spends one of the account's <c>MOSAIC_RATE_LIMIT_CHECKOUT_*</c> budget. Nothing is stored: the
///         subscription's event names the account (UC-75 step 3). The provider unreachable or refusing is told as
///         unavailable, without its answer.
///     </para>
/// </remarks>
public class StartCheckoutCommandHandler(
    AccountLimits limits,
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<Subscription, long> subscriptions,
    IBillingProvider provider,
    ITargetRateLimiter limiter,
    TimeProvider clock,
    ILogger<StartCheckoutCommandHandler> logger)
    : ICommandHandlerAsync<StartCheckoutCommand, StartCheckoutCommandOutput>
{
    public async Task<DataOutput<StartCheckoutCommandOutput?>> HandleAsync(StartCheckoutCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!limits.PaymentsEnabled)
        {
            MosaicMetrics.Checkout("payments-disabled");

            return Failure(SubscriptionMessages.PaymentsDisabled);
        }

        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("checkout");

            return Failure(SubscriptionMessages.AgentDeviceCannotSubscribe);
        }

        if (BillingPlans.Named(command.Plan, command.Period) is not { } choice)
        {
            MosaicMetrics.Checkout("plan-invalid");

            return Failure(SubscriptionMessages.PlanInvalid);
        }

        var account = await accounts.Query()
            .Where(x => x.PublicId == command.AccountId)
            .Select(x => new { x.Id, x.Email, x.EmailVerified })
            .FirstOrDefaultAsync(cancellationToken);

        if (account is null)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        var id = account.Id;

        var subscription = await subscriptions.Query().FirstOrDefaultAsync(x => x.AccountId == id, cancellationToken);

        if (subscription is { Source: SubscriptionSource.Paid, Status: SubscriptionStatus.Unpaid })
        {
            MosaicMetrics.Checkout("subscription-unpaid");

            return Failure(SubscriptionMessages.SubscriptionUnpaid);
        }

        if (subscription is not null && subscription.AcceptsUploads(clock.GetUtcNow()))
        {
            MosaicMetrics.Checkout("subscription-live");

            return Failure(SubscriptionMessages.SubscriptionLive);
        }

        if (!limiter.TryAcquire(RateLimitScopes.Checkout, command.AccountId.ToString()))
        {
            MosaicMetrics.Checkout("rate-limited");
            logger.LogWarning("Refused a checkout: the account spent its budget");

            return RateLimitedOutput.Refuse<StartCheckoutCommandOutput?>(IdentityMessages.TooManyAttempts,
                limiter.WindowOf(RateLimitScopes.Checkout));
        }

        // The provider joins a customer it already knows by this email without asking them to prove it, so only an email
        // Heimdall verified is given; the checkout then shows it and cannot change it. Without one, the customer types
        // theirs, and an email that is already a customer's is sent a code first.
        var request = CheckoutRequest.ForSubscription(BillingPlans.CodeOf(choice.Plan),
            BillingPlans.CycleOf(choice.Period), command.AccountId.ToString("D"), CheckoutStyles.Hosted,
            customerEmail: account.EmailVerified ? account.Email : null);
        var checkout = await provider.CreateCheckoutAsync(request, Guid.NewGuid().ToString("N"), cancellationToken);

        if (checkout is not { Outcome: BillingOutcomes.Ok, Value: { Url: { } url } session })
        {
            MosaicMetrics.Checkout("unavailable");
            logger.LogWarning("Could not start a checkout: the provider answered {Outcome}", checkout.Outcome);

            return Failure(SubscriptionMessages.BillingUnavailable);
        }

        MosaicMetrics.Checkout("started");
        logger.LogInformation("Started a checkout for {Plan} {Period}", choice.Plan, choice.Period);

        return DataOutput<StartCheckoutCommandOutput?>.New
            .WithData(new StartCheckoutCommandOutput { CheckoutId = session.Id, CheckoutUrl = url.AbsoluteUri })
            .WithMessage(SubscriptionMessages.CheckoutStarted);
    }

    private static DataOutput<StartCheckoutCommandOutput?> Failure(string message) =>
        DataOutput<StartCheckoutCommandOutput?>.New.WithError(message);
}
