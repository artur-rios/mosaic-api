using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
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
///     Opens Paddle's customer portal for the account's paid subscription (UC-74 step 1, FR-BL-08): Paddle creates a
///     session for the account's customer and subscription, sent nothing but Paddle's own identifiers, and the app opens
///     its overview, or the page that cancels the subscription or updates its payment method.
/// </summary>
/// <remarks>
///     <para>
///         With payments off there is nothing to manage: the endpoint does not exist. Only a full device manages billing
///         (§7). The subscription must be Paddle's, with its customer, and live: active, past due while Paddle retries, or
///         cancelled within the period paid, whose portal still shows its invoices. A grant has nothing in Paddle (409).
///     </para>
///     <para>
///         Each session spends one of the account's <c>MOSAIC_RATE_LIMIT_PORTAL_*</c> budget. What the User does in the
///         portal reaches the server as Paddle's notifications (UC-75, step 3). The links carry the customer's token: they
///         are answered and never logged or stored (BR-67).
///     </para>
/// </remarks>
public class OpenPortalCommandHandler(
    AccountLimits limits,
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<Subscription, long> subscriptions,
    IPaddleClient paddle,
    ITargetRateLimiter limiter,
    TimeProvider clock,
    ILogger<OpenPortalCommandHandler> logger)
    : ICommandHandlerAsync<OpenPortalCommand, OpenPortalCommandOutput>
{
    public async Task<DataOutput<OpenPortalCommandOutput?>> HandleAsync(OpenPortalCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!limits.PaymentsEnabled)
        {
            MosaicMetrics.PortalSession("payments-disabled");

            return Failure(SubscriptionMessages.PaymentsDisabled);
        }

        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("portal");

            return Failure(SubscriptionMessages.AgentDeviceCannotManageBilling);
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

        if (subscription is not
            {
                Source: SubscriptionSource.Paddle, PaddleCustomerId: { } customerId,
                PaddleSubscriptionId: { } subscriptionId
            } || !subscription.AcceptsUploads(clock.GetUtcNow()))
        {
            MosaicMetrics.PortalSession("no-paid-subscription");

            return Failure(SubscriptionMessages.NoPaidSubscriptionToManage);
        }

        if (!limiter.TryAcquire(RateLimitScopes.Portal, command.AccountId.ToString()))
        {
            MosaicMetrics.PortalSession("rate-limited");
            logger.LogWarning("Refused a customer portal session: the account spent its budget");

            return RateLimitedOutput.Refuse<OpenPortalCommandOutput?>(IdentityMessages.TooManyAttempts,
                limiter.WindowOf(RateLimitScopes.Portal));
        }

        if (await paddle.CreatePortalSessionAsync(customerId, subscriptionId, cancellationToken) is not { } session)
        {
            MosaicMetrics.PortalSession("unavailable");

            return Failure(SubscriptionMessages.PortalUnavailable);
        }

        MosaicMetrics.PortalSession("opened");
        logger.LogInformation("Opened a customer portal session");

        return DataOutput<OpenPortalCommandOutput?>.New
            .WithData(new OpenPortalCommandOutput
            {
                Overview = session.Overview.AbsoluteUri,
                Cancel = session.Cancel?.AbsoluteUri,
                UpdatePaymentMethod = session.UpdatePaymentMethod?.AbsoluteUri
            })
            .WithMessage(SubscriptionMessages.PortalOpened);
    }

    private static DataOutput<OpenPortalCommandOutput?> Failure(string message) =>
        DataOutput<OpenPortalCommandOutput?>.New.WithError(message);
}
