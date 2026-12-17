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
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Previews a change of plan (UC-73 step 1, FR-BL-05): the server checks it as it would the change
///     (<see cref="PlanChangeCheck" />), and says when the payment provider applies it and the new plan's price from the
///     provider's catalogue, so the app shows them before the User confirms.
/// </summary>
/// <remarks>
///     Nothing is stored and nothing is asked of the provider but its prices, read through <see cref="IPlanPrices" />'
///     cache: a preview spends none of the account's <c>MOSAIC_RATE_LIMIT_PLAN_CHANGE_*</c> budget.
/// </remarks>
public class PreviewPlanChangeQueryHandler(
    AccountLimits limits,
    IPlanPrices prices,
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<Subscription, long> subscriptions,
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
        var (change, refusal) = PlanChangeCheck.Check(subscription, account.StoredBytes, query.Plan, query.Period,
            clock.GetUtcNow());

        if (change is null)
        {
            MosaicMetrics.PlanChange("preview", refusal!.Code);

            return Refused(refusal);
        }

        var price = (await prices.GetAsync(cancellationToken)).FirstOrDefault(x => x.Choice == change.Target);

        MosaicMetrics.PlanChange("preview", "previewed");

        return DataOutput<PreviewPlanChangeQueryOutput?>.New
            .WithData(new PreviewPlanChangeQueryOutput
            {
                Plan = change.Target.Plan.ToString(),
                Period = change.Target.Period.ToString(),
                When = change.Timing.ToString(),
                EffectiveAt = change.Timing == PlanChangeTiming.Now ? null : change.Renewal,
                Price = price is null ? null : PlanPriceOutput.Of(price)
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
