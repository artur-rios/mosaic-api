using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Payments;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Paddle;

/// <summary>
///     <see cref="IScheduledChangeNotice" /> through <see cref="IPaddleClient" />: <c>PATCH /subscriptions/{id}</c> with the
///     scheduled price and <c>do_not_bill</c> (<see cref="PlanChangeCheck.NoticeOf" />). Nothing of the subscription is
///     logged (NFR-10).
/// </summary>
public sealed class PaddleScheduledChangeNotice(
    IAsyncRepository<Subscription, long> subscriptions,
    IPaddleClient paddle,
    PaddlePrices prices,
    TimeProvider clock,
    ILogger<PaddleScheduledChangeNotice> logger) : IScheduledChangeNotice
{
    public async Task<PaddleUpdate?> SendAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        if (PlanChangeCheck.NoticeOf(subscription, prices) is not { } change)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        subscription.ScheduledSentAt = now;
        subscription.UpdatedAt = now;

        if (!(await subscriptions.UpdateAsync(subscription, cancellationToken)).Success)
        {
            logger.LogWarning("Did not tell Paddle of a scheduled change: the subscription changed meanwhile");
            MosaicMetrics.PlanChange("notice", "not-saved");

            return null;
        }

        var update = await paddle.ChangeItemsAsync(change, cancellationToken);

        if (update.Refused && update.Outcome != PaddleUpdateOutcome.RenewalLocked)
        {
            subscription.ScheduledSentAt = null;
            subscription.UpdatedAt = clock.GetUtcNow();

            if (!(await subscriptions.UpdateAsync(subscription, CancellationToken.None)).Success)
            {
                logger.LogWarning("Paddle refused a scheduled change, and the subscription could not be marked untold");
            }
        }

        var outcome = update.Outcome switch
        {
            PaddleUpdateOutcome.Updated => "sent",
            PaddleUpdateOutcome.RenewalLocked => "renewal-locked",
            PaddleUpdateOutcome.Unavailable => "unavailable",
            _ => "refused"
        };

        MosaicMetrics.PlanChange("notice", outcome);
        logger.Log(update.Outcome == PaddleUpdateOutcome.Updated ? LogLevel.Information : LogLevel.Warning,
            "Told Paddle of a scheduled change: {Outcome}", outcome);

        return update;
    }
}
