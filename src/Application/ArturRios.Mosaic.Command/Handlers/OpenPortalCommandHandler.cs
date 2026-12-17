using ArturRios.Billing;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Opens the payment provider's customer area for the account's paid subscription (UC-74 step 1, FR-BL-08): the
///     provider creates a session for the account's customer, sent nothing but its own identifier, and the app opens it.
///     There the User sees the invoices, changes the card, pays a bill overdue, and cancels the subscription.
/// </summary>
/// <remarks>
///     <para>
///         With payments off there is nothing to manage: the endpoint does not exist. Only a full device manages billing
///         (§7). The subscription must be paid, with its customer, and not ended: active, past due while the provider
///         retries, cancelled until the provider ends it, or suspended for a payment overdue, which is paid there. A grant
///         has nothing at the provider (409).
///     </para>
///     <para>
///         Each session spends one of the account's <c>MOSAIC_RATE_LIMIT_PORTAL_*</c> budget. What the User does in the
///         customer area comes back as the provider's events (UC-75). The link is never logged (NFR-10).
///     </para>
/// </remarks>
public class OpenPortalCommandHandler(
    AccountLimits limits,
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<Subscription, long> subscriptions,
    IBillingProvider provider,
    ITargetRateLimiter limiter,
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
                Source: SubscriptionSource.Paid, ProviderCustomerId: { } customerId,
                ProviderSubscriptionId: { } subscriptionId,
                Status: SubscriptionStatus.Active or SubscriptionStatus.PastDue or SubscriptionStatus.Cancelled
                or SubscriptionStatus.Unpaid
            })
        {
            MosaicMetrics.PortalSession("no-paid-subscription");

            return Failure(SubscriptionMessages.NoPaidSubscriptionToManage);
        }

        if (!limiter.TryAcquire(RateLimitScopes.Portal, command.AccountId.ToString()))
        {
            MosaicMetrics.PortalSession("rate-limited");
            logger.LogWarning("Refused a customer area session: the account spent its budget");

            return RateLimitedOutput.Refuse<OpenPortalCommandOutput?>(IdentityMessages.TooManyAttempts,
                limiter.WindowOf(RateLimitScopes.Portal));
        }

        var session = await provider.CreatePortalSessionAsync(customerId, subscriptionId, cancellationToken);

        if (session is not { Outcome: BillingOutcomes.Ok, Value: { } url })
        {
            MosaicMetrics.PortalSession("unavailable");
            logger.LogWarning("Could not open a customer area session: the provider answered {Outcome}", session.Outcome);

            return Failure(SubscriptionMessages.BillingUnavailable);
        }

        MosaicMetrics.PortalSession("opened");
        logger.LogInformation("Opened a customer area session");

        return DataOutput<OpenPortalCommandOutput?>.New
            .WithData(new OpenPortalCommandOutput { Url = url.AbsoluteUri })
            .WithMessage(SubscriptionMessages.PortalOpened);
    }

    private static DataOutput<OpenPortalCommandOutput?> Failure(string message) =>
        DataOutput<OpenPortalCommandOutput?>.New.WithError(message);
}
