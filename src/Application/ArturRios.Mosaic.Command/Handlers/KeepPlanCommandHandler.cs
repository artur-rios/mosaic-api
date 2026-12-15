using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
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
///     Keeps the plan, clearing a scheduled change (UC-73 AF-04). One Paddle was not told of is only cleared; one it was
///     told of is undone in Paddle first, billing the current plan again with nothing charged, and cleared only once
///     Paddle has.
/// </summary>
/// <remarks>
///     <para>
///         Once Paddle undid it, the subscription's last event moves up to Paddle's time of the undoing: Paddle's earlier
///         notification of the scheduled price, still on its way, is then older than what the server holds and skipped
///         (UC-75 AF-03), never applying the smaller plan.
///     </para>
///     <para>
///         With nothing scheduled there is nothing to clear, and the answer is the same. Undoing in Paddle spends one of
///         the account's <c>MOSAIC_RATE_LIMIT_PLAN_CHANGE_*</c> budget. Nothing of the account is logged (NFR-10).
///     </para>
/// </remarks>
public class KeepPlanCommandHandler(
    AccountLimits limits,
    PaddlePrices prices,
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncRepository<Subscription, long> subscriptions,
    IPaddleClient paddle,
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

        if (subscription.ScheduledSentAt is not null)
        {
            if (!limiter.TryAcquire(RateLimitScopes.PlanChange, command.AccountId.ToString()))
            {
                MosaicMetrics.PlanChange("keep", "rate-limited");

                return RateLimitedOutput.Refuse<KeepPlanCommandOutput?>(IdentityMessages.TooManyAttempts,
                    limiter.WindowOf(RateLimitScopes.PlanChange));
            }

            var undo = PlanChangeCheck.NoticeOf(subscription, prices, undo: true);
            var update = undo is null
                ? new PaddleUpdate(PaddleUpdateOutcome.Refused)
                : await paddle.ChangeItemsAsync(undo, cancellationToken);

            if (update.Outcome != PaddleUpdateOutcome.Updated)
            {
                return Refused(PlanChangeAnswers.RefusalOf(update.Outcome));
            }

            if (update.UpdatedAt is { } undoneAt && (subscription.LastEventAt is not { } last || undoneAt > last))
            {
                subscription.LastEventAt = undoneAt;
            }
        }

        subscription.ClearSchedule();
        subscription.UpdatedAt = clock.GetUtcNow();

        if (!(await subscriptions.UpdateAsync(subscription, CancellationToken.None)).Success)
        {
            return Refused(PlanChangeAnswers.NotSaved);
        }

        var view = SubscriptionView.Of(subscription, clock.GetUtcNow(), account.StoredBytes, settings.DowngradeWarning);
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
