using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Previews a change of plan (UC-73 step 1, FR-BL-05): the server checks it as it would the change
///     (<see cref="PlanChangeCheck" />), then asks Paddle what it would charge, so the app says when it applies and what is
///     charged before the User confirms.
/// </summary>
/// <remarks>
///     Nothing is stored and Paddle changes nothing. Each preview spends one of the account's
///     <c>MOSAIC_RATE_LIMIT_PLAN_CHANGE_*</c> budget, as the change does; a refusal found before Paddle is asked spends
///     none.
/// </remarks>
public class PreviewPlanChangeQueryHandler(
    AccountLimits limits,
    PaddlePrices prices,
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<Subscription, long> subscriptions,
    IPaddleClient paddle,
    ITargetRateLimiter limiter,
    TimeProvider clock)
    : IQueryHandlerAsync<PreviewPlanChangeQuery, PreviewPlanChangeQueryOutput>
{
    public async Task<DataOutput<PreviewPlanChangeQueryOutput?>> HandleAsync(PreviewPlanChangeQuery query,
        CancellationToken cancellationToken = default)
    {
        if (!limits.PaymentsEnabled)
        {
            return Failure(SubscriptionMessages.PaymentsDisabled);
        }

        if (query.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("plan-change");

            return Failure(SubscriptionMessages.AgentDeviceCannotChangePlan);
        }

        var account = await accounts.Query()
            .Where(x => x.PublicId == query.AccountId)
            .Select(x => new { x.Id, x.StoredBytes })
            .FirstOrDefaultAsync(cancellationToken);

        if (account is null)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        var subscription = await subscriptions.Query()
            .FirstOrDefaultAsync(x => x.AccountId == account.Id, cancellationToken);
        var (change, refusal) = PlanChangeCheck.Check(subscription, account.StoredBytes, query.Plan, query.Period, prices,
            clock.GetUtcNow());

        if (change is null)
        {
            MosaicMetrics.PlanChange("preview", refusal!.Code);

            return Refused(refusal);
        }

        if (!limiter.TryAcquire(RateLimitScopes.PlanChange, query.AccountId.ToString()))
        {
            MosaicMetrics.PlanChange("preview", "rate-limited");

            return RateLimitedOutput.Refuse<PreviewPlanChangeQueryOutput?>(IdentityMessages.TooManyAttempts,
                limiter.WindowOf(RateLimitScopes.PlanChange));
        }

        var preview = await paddle.PreviewItemsChangeAsync(change.Paddle, cancellationToken);

        if (preview.Outcome != PaddleUpdateOutcome.Updated)
        {
            var paddleRefusal = PlanChangeAnswers.RefusalOf(preview.Outcome);
            MosaicMetrics.PlanChange("preview", paddleRefusal.Code);

            return Refused(paddleRefusal);
        }

        MosaicMetrics.PlanChange("preview", "previewed");
        var now = change.Timing == PlanChangeTiming.Now;

        return DataOutput<PreviewPlanChangeQueryOutput?>.New
            .WithData(new PreviewPlanChangeQueryOutput
            {
                Plan = change.Target.Plan.ToString(),
                Period = change.Target.Period.ToString(),
                When = change.Timing.ToString(),
                EffectiveAt = now ? null : change.Renewal,
                ChargeNow = preview.ChargeNow is { } charge ? new PlanChargeOutput(charge.Minor, charge.Currency) : null,
                Renewal = preview.Renewal is { } renewal
                    ? new PlanChargeOutput(renewal.Minor, renewal.Currency, preview.RenewsAt ?? change.Renewal)
                    : null
            })
            .WithMessage(SubscriptionMessages.PlanChangePreviewed);
    }

    private static DataOutput<PreviewPlanChangeQueryOutput?> Failure(string message) =>
        DataOutput<PreviewPlanChangeQueryOutput?>.New.WithError(message);

    private static DataOutput<PreviewPlanChangeQueryOutput?> Refused(PlanChangeRefusal refusal) =>
        DataOutput<PreviewPlanChangeQueryOutput?>.New
            .WithData(new PreviewPlanChangeQueryOutput { Refusal = refusal })
            .WithError(refusal.Message);
}
