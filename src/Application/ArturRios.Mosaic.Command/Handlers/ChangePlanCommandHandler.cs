using ArturRios.Billing;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Billing;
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
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Changes the plan of an active paid subscription (UC-73, FR-BL-05, FR-BL-06), as <see cref="PlanChangeCheck" />
///     decides: every change is asked of the payment provider at once, which applies it now or schedules it for the
///     renewal by its own rule (<see cref="PlanChanges.TimingOf" />).
/// </summary>
/// <remarks>
///     <para>
///         <b>At once (step 2).</b> The provider charges for the change and keeps it only if it is paid. The server stores
///         nothing: the provider's event applies the plan (UC-75, BR-67). A refusal, such as a declined card, changes
///         nothing.
///     </para>
///     <para>
///         <b>At the renewal (step 3, AF-01).</b> The provider schedules it, and the server keeps a record of it in the
///         subscription, which the devices see and the downgrade warning reads (FR-BL-07), until an event shows it applied
///         or dropped. The devices are told <c>SubscriptionChanged</c>. The provider has scheduled it whether or not the
///         record is saved: a record that cannot be saved is logged, and the change answered all the same.
///     </para>
///     <para>
///         Every change spends one of the account's <c>MOSAIC_RATE_LIMIT_PLAN_CHANGE_*</c> budget. Nothing of the account
///         is logged (NFR-10).
///     </para>
/// </remarks>
public class ChangePlanCommandHandler(
    AccountLimits limits,
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncRepository<Subscription, long> subscriptions,
    IBillingProvider provider,
    ILiveConnections liveConnections,
    SubscriptionSettings settings,
    ITargetRateLimiter limiter,
    TimeProvider clock,
    ILogger<ChangePlanCommandHandler> logger)
    : ICommandHandlerAsync<ChangePlanCommand, ChangePlanCommandOutput>
{
    public async Task<DataOutput<ChangePlanCommandOutput?>> HandleAsync(ChangePlanCommand command,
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
        var (change, refusal) = PlanChangeCheck.Check(subscription, account.StoredBytes, command.Plan, command.Period,
            clock.GetUtcNow());

        if (change is null)
        {
            return Refused(refusal!);
        }

        if (!limiter.TryAcquire(RateLimitScopes.PlanChange, command.AccountId.ToString()))
        {
            MosaicMetrics.PlanChange("change", "rate-limited");

            return RateLimitedOutput.Refuse<ChangePlanCommandOutput?>(IdentityMessages.TooManyAttempts,
                limiter.WindowOf(RateLimitScopes.PlanChange));
        }

        // Not the request's token from here on: a change the provider may have made is answered and recorded.
        var changed = await provider.ChangePlanAsync(change.SubscriptionId, BillingPlans.CodeOf(change.Target.Plan),
            BillingPlans.CycleOf(change.Target.Period), Guid.NewGuid().ToString("N"), CancellationToken.None);

        if (changed.Outcome != BillingOutcomes.Ok)
        {
            logger.LogInformation("The provider did not change a plan: it answered {Outcome}", changed.Outcome);

            return Refused(PlanChangeAnswers.RefusalOf(changed.Outcome));
        }

        return change.Timing == PlanChangeTiming.Now
            ? ChangedNow(change)
            : await ScheduledAsync(command.AccountId, subscription!, account.StoredBytes, change);
    }

    /// <summary>The change the provider applied at once (step 2); its event applies the plan.</summary>
    private DataOutput<ChangePlanCommandOutput?> ChangedNow(AcceptedPlanChange change)
    {
        MosaicMetrics.PlanChange("change", "now");
        logger.LogInformation("Changed a plan to {Plan} {Period} at once", change.Target.Plan, change.Target.Period);

        return DataOutput<ChangePlanCommandOutput?>.New
            .WithData(new ChangePlanCommandOutput
            {
                Plan = change.Target.Plan.ToString(),
                Period = change.Target.Period.ToString(),
                When = PlanChangeTiming.Now.ToString()
            })
            .WithMessage(SubscriptionMessages.PlanChanging);
    }

    /// <summary>Records the change the provider scheduled for the renewal (step 3, AF-01), and tells the devices.</summary>
    private async Task<DataOutput<ChangePlanCommandOutput?>> ScheduledAsync(Guid accountId, Subscription subscription,
        long storedBytes, AcceptedPlanChange change)
    {
        var saved = await SubscriptionUpdates.SaveAsync(subscriptions, subscription, current =>
        {
            // Read again after an event: still the subscription changed, on the plan changed from.
            if (current is not { ProviderSubscriptionId: { } id, Period: { } period, CurrentPeriodEndsAt: { } renewal }
                || id != change.SubscriptionId || new PlanChoice(current.Plan, period) != change.Current)
            {
                return false;
            }

            current.Schedule(change.Target, renewal);

            return true;
        }, clock);

        var now = clock.GetUtcNow();
        SubscriptionView? view = null;

        if (saved is null)
        {
            logger.LogWarning("The provider scheduled a change of plan the server could not record: an event of the "
                              + "subscription clears it at the renewal");
        }
        else
        {
            view = SubscriptionView.Of(saved, now, storedBytes, settings.DowngradeWarning);
            await liveConnections.SubscriptionChangedAsync(accountId, view, CancellationToken.None);
        }

        MosaicMetrics.PlanChange("change", "scheduled");
        logger.LogInformation("Scheduled a change of plan to {Plan} {Period} for the renewal", change.Target.Plan,
            change.Target.Period);

        return DataOutput<ChangePlanCommandOutput?>.New
            .WithData(new ChangePlanCommandOutput
            {
                Plan = change.Target.Plan.ToString(),
                Period = change.Target.Period.ToString(),
                When = PlanChangeTiming.Renewal.ToString(),
                EffectiveAt = saved?.ScheduledAt ?? change.Renewal,
                Subscription = view
            })
            .WithMessage(SubscriptionMessages.PlanChangeScheduled);
    }

    private static DataOutput<ChangePlanCommandOutput?> Failure(string message) =>
        DataOutput<ChangePlanCommandOutput?>.New.WithError(message);

    private static DataOutput<ChangePlanCommandOutput?> Refused(PlanChangeRefusal refusal)
    {
        MosaicMetrics.PlanChange("change", refusal.Code);

        return DataOutput<ChangePlanCommandOutput?>.New
            .WithData(new ChangePlanCommandOutput { Refusal = refusal })
            .WithError(refusal.Message);
    }
}
