using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Starts a checkout for a plan and a period (UC-72 step 2, FR-BL-03): Paddle creates the transaction of the plan's
///     price, carrying the account's public identifier and nothing else of it, and the app opens Paddle's checkout for it.
/// </summary>
/// <remarks>
///     <para>
///         With payments off there is nothing to sell: the endpoint does not exist. Only a full device subscribes (§7). An
///         account whose subscription is live (active, past due, cancelled within the period paid, or a grant) is refused
///         (AF-04): it changes the plan instead (UC-73). An ended one subscribes again (UC-76 AF-01).
///     </para>
///     <para>
///         Each checkout spends one of the account's <c>MOSAIC_RATE_LIMIT_CHECKOUT_*</c> budget. Nothing is stored: the
///         payment's notification names the account (UC-75 step 3). Paddle unreachable, refusing, or answering no usable
///         checkout address is told as unavailable, without Paddle's body.
///     </para>
/// </remarks>
public class StartCheckoutCommandHandler(
    AccountLimits limits,
    PaddlePrices prices,
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<Subscription, long> subscriptions,
    IPaddleClient paddle,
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

        if (ChoiceOf(command) is not { } choice || prices.IdOf(choice) is not { } priceId)
        {
            MosaicMetrics.Checkout("plan-invalid");

            return Failure(SubscriptionMessages.PlanInvalid);
        }

        var accountId = await accounts.Query()
            .Where(x => x.PublicId == command.AccountId)
            .Select(x => (long?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (accountId is not { } id)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        var subscription = await subscriptions.Query().FirstOrDefaultAsync(x => x.AccountId == id, cancellationToken);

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

        if (await paddle.CreateCheckoutAsync(priceId, command.AccountId, cancellationToken) is not { } checkout)
        {
            MosaicMetrics.Checkout("unavailable");

            return Failure(SubscriptionMessages.CheckoutUnavailable);
        }

        MosaicMetrics.Checkout("started");
        logger.LogInformation("Started a checkout for {Plan} {Period}", choice.Plan, choice.Period);

        return DataOutput<StartCheckoutCommandOutput?>.New
            .WithData(new StartCheckoutCommandOutput
            {
                TransactionId = checkout.TransactionId,
                CheckoutUrl = checkout.Url.AbsoluteUri
            })
            .WithMessage(SubscriptionMessages.CheckoutStarted);
    }

    /// <summary>The plan and period the command names, by their exact names; null for anything else.</summary>
    private static PlanChoice? ChoiceOf(StartCheckoutCommand command) =>
        Named<Plan>(command.Plan) is { } plan && Named<BillingPeriod>(command.Period) is { } period
            ? new PlanChoice(plan, period)
            : null;

    private static T? Named<T>(string? name) where T : struct, Enum =>
        Enum.GetValues<T>().Select(value => (T?)value).FirstOrDefault(value => value.ToString() == name);

    private static DataOutput<StartCheckoutCommandOutput?> Failure(string message) =>
        DataOutput<StartCheckoutCommandOutput?>.New.WithError(message);
}
