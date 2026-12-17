using ArturRios.Billing;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Billing;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Keeps the plan, clearing a scheduled change (UC-73 AF-04): the payment provider is asked to keep the current plan
///     and period, which drops the change it scheduled, and the server clears its record of it once the provider has.
/// </summary>
/// <remarks>
///     <para>
///         With nothing scheduled, nothing is asked and the plan is kept. The provider's refusal, or the provider
///         unreachable, keeps the change scheduled. Once the provider dropped it, a record the server cannot clear is
///         logged and the plan answered kept: an event of the subscription clears it at the renewal.
///     </para>
///     <para>
///         Asking the provider spends one of the account's <c>MOSAIC_RATE_LIMIT_PLAN_CHANGE_*</c> budget. The devices are
///         told <c>SubscriptionChanged</c>. Nothing of the account is logged (NFR-10).
///     </para>
/// </remarks>
public class KeepPlanCommandHandler(
    AccountLimits limits,
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncRepository<Subscription, long> subscriptions,
    IBillingProvider provider,
    ILiveConnections liveConnections,
    SubscriptionSettings settings,
    ITargetRateLimiter limiter,
    TimeProvider clock,
    ILogger<KeepPlanCommandHandler> logger)
    : ICommandHandlerAsync<KeepPlanCommand, KeepPlanCommandOutput>
{
    public async Task<DataOutput<KeepPlanCommandOutput?>> HandleAsync(KeepPlanCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!limits.PaymentsEnabled)
        {
            return Failure(SubscriptionMessages.PaymentsDisabled);
        }

        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("plan-change");

            return Failure(SubscriptionMessages.AgentDeviceCannotChangePlan);
        }

        var account = await accounts.Query()
            .Where(x => x.PublicId == command.AccountId)
            .Select(x => new { x.Id, x.StoredBytes })
            .FirstOrDefaultAsync(cancellationToken);

        if (account is null)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        var subscription = await subscriptions.Query()
            .FirstOrDefaultAsync(x => x.AccountId == account.Id, cancellationToken);

        if (subscription?.ScheduledPlan is null)
        {
            return Kept(subscription, account.StoredBytes);
        }

        if (!limiter.TryAcquire(RateLimitScopes.PlanChange, command.AccountId.ToString()))
        {
            MosaicMetrics.PlanChange("keep", "rate-limited");

            return RateLimitedOutput.Refuse<KeepPlanCommandOutput?>(IdentityMessages.TooManyAttempts,
                limiter.WindowOf(RateLimitScopes.PlanChange));
        }

        if (subscription is { ProviderSubscriptionId: { } subscriptionId, Period: { } period })
        {
            // Not the request's token from here on: a change the provider may have dropped is answered and recorded.
            var kept = await provider.ChangePlanAsync(subscriptionId, BillingPlans.CodeOf(subscription.Plan),
                BillingPlans.CycleOf(period), Guid.NewGuid().ToString("N"), CancellationToken.None);

            if (kept.Outcome != BillingOutcomes.Ok)
            {
                logger.LogInformation("The provider did not drop a scheduled change: it answered {Outcome}", kept.Outcome);

                return Refused(PlanChangeAnswers.RefusalOf(kept.Outcome));
            }
        }

        var saved = await SubscriptionUpdates.SaveAsync(subscriptions, subscription, current =>
        {
            current.ClearSchedule();

            return true;
        }, clock);

        if (saved is null)
        {
            logger.LogWarning("The provider dropped a scheduled change the server could not clear: an event of the "
                              + "subscription clears it at the renewal");

            return Kept(subscription, account.StoredBytes);
        }

        var view = SubscriptionView.Of(saved, clock.GetUtcNow(), account.StoredBytes, settings.DowngradeWarning);
        await liveConnections.SubscriptionChangedAsync(command.AccountId, view, CancellationToken.None);

        MosaicMetrics.PlanChange("keep", "kept");
        logger.LogInformation("Cleared a scheduled change of plan");

        return DataOutput<KeepPlanCommandOutput?>.New
            .WithData(new KeepPlanCommandOutput { Subscription = view })
            .WithMessage(SubscriptionMessages.PlanKept);
    }

    private DataOutput<KeepPlanCommandOutput?> Kept(Subscription? subscription, long storedBytes) =>
        DataOutput<KeepPlanCommandOutput?>.New
            .WithData(new KeepPlanCommandOutput
            {
                Subscription = subscription is null
                    ? null
                    : SubscriptionView.Of(subscription, clock.GetUtcNow(), storedBytes, settings.DowngradeWarning)
            })
            .WithMessage(SubscriptionMessages.PlanKept);

    private static DataOutput<KeepPlanCommandOutput?> Failure(string message) =>
        DataOutput<KeepPlanCommandOutput?>.New.WithError(message);

    private static DataOutput<KeepPlanCommandOutput?> Refused(PlanChangeRefusal refusal)
    {
        MosaicMetrics.PlanChange("keep", refusal.Code);

        return DataOutput<KeepPlanCommandOutput?>.New
            .WithData(new KeepPlanCommandOutput { Refusal = refusal })
            .WithError(refusal.Message);
    }
}
