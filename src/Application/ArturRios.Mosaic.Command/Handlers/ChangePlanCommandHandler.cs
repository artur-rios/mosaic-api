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
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Changes the plan of an active paid subscription (UC-73, FR-BL-05, FR-BL-06), as <see cref="PlanChangeCheck" />
///     decides: a change that makes nothing smaller is asked of Paddle at once, and one that makes anything smaller, or any
///     change paid with Pix, is scheduled for the renewal.
/// </summary>
/// <remarks>
///     <para>
///         <b>At once (step 2).</b> Paddle charges the difference for the rest of the period and keeps the change only if
///         it is paid. The server stores nothing: Paddle's notification applies the plan (UC-75, BR-67). A declined payment
///         changes nothing.
///     </para>
///     <para>
///         <b>At the renewal (step 3, AF-01).</b> The server keeps the change in the subscription, and nothing goes to
///         Paddle then: the daily job tells Paddle shortly before the renewal (<see cref="IScheduledChangeNotice" />). A
///         change scheduled when the renewal is that close already is told to Paddle at once, and one Paddle refuses for its
///         renewal under way is not scheduled. The devices are told <c>SubscriptionChanged</c>.
///     </para>
///     <para>
///         Every change asked of Paddle spends one of the account's <c>MOSAIC_RATE_LIMIT_PLAN_CHANGE_*</c> budget, as a
///         scheduled one does. Nothing of the account is logged (NFR-10).
///     </para>
/// </remarks>
public class ChangePlanCommandHandler(
    AccountLimits limits,
    PaddlePrices prices,
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncRepository<Subscription, long> subscriptions,
    IPaddleClient paddle,
    IScheduledChangeNotice notice,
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
            prices, clock.GetUtcNow());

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

        return change.Timing == PlanChangeTiming.Now
            ? await ChangeNowAsync(change, cancellationToken)
            : await ScheduleAsync(command.AccountId, subscription!, account.StoredBytes, change);
    }

    /// <summary>Asks Paddle for the change at once (step 2); its notification applies the plan.</summary>
    private async Task<DataOutput<ChangePlanCommandOutput?>> ChangeNowAsync(AcceptedPlanChange change,
        CancellationToken cancellationToken)
    {
        var update = await paddle.ChangeItemsAsync(change.Paddle, cancellationToken);

        if (update.Outcome != PaddleUpdateOutcome.Updated)
        {
            return Refused(PlanChangeAnswers.RefusalOf(update.Outcome));
        }

        MosaicMetrics.PlanChange("change", "now");
        logger.LogInformation("Asked Paddle to change a plan to {Plan} {Period} at once", change.Target.Plan,
            change.Target.Period);

        return DataOutput<ChangePlanCommandOutput?>.New
            .WithData(new ChangePlanCommandOutput
            {
                Plan = change.Target.Plan.ToString(),
                Period = change.Target.Period.ToString(),
                When = PlanChangeTiming.Now.ToString()
            })
            .WithMessage(SubscriptionMessages.PlanChanging);
    }

    /// <summary>
    ///     Schedules the change for the renewal (step 3, AF-01), telling Paddle at once only when the renewal is within
    ///     <see cref="PlanChanges.PaddleNotice" />, as the daily job would have.
    /// </summary>
    private async Task<DataOutput<ChangePlanCommandOutput?>> ScheduleAsync(Guid accountId, Subscription subscription,
        long storedBytes, AcceptedPlanChange change)
    {
        var now = clock.GetUtcNow();
        subscription.Schedule(change.Target, change.Renewal);
        subscription.UpdatedAt = now;

        // Not the request's token from here on: a change that has begun to be saved is saved or not, never half.
        if (!(await subscriptions.UpdateAsync(subscription, CancellationToken.None)).Success)
        {
            return Refused(PlanChangeAnswers.NotSaved);
        }

        if (change.Renewal - now <= PlanChanges.PaddleNotice
            && await notice.SendAsync(subscription, CancellationToken.None) is { Outcome: PaddleUpdateOutcome.RenewalLocked })
        {
            // Paddle is renewing it now: the change would miss this renewal, so it is not scheduled at all.
            subscription.ClearSchedule();
            subscription.UpdatedAt = clock.GetUtcNow();
            await subscriptions.UpdateAsync(subscription, CancellationToken.None);

            return Refused(PlanChangeAnswers.RefusalOf(PaddleUpdateOutcome.RenewalLocked));
        }

        var view = SubscriptionView.Of(subscription, now, storedBytes, settings.DowngradeWarning);
        await liveConnections.SubscriptionChangedAsync(accountId, view, CancellationToken.None);

        MosaicMetrics.PlanChange("change", "scheduled");
        logger.LogInformation("Scheduled a change of plan to {Plan} {Period} for the renewal", change.Target.Plan,
            change.Target.Period);

        return DataOutput<ChangePlanCommandOutput?>.New
            .WithData(new ChangePlanCommandOutput
            {
                Plan = change.Target.Plan.ToString(),
                Period = change.Target.Period.ToString(),
                When = PlanChangeTiming.Renewal.ToString(),
                EffectiveAt = change.Renewal,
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
