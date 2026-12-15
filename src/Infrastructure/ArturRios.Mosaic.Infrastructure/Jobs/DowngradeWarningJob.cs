using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Jobs;
using ArturRios.Mosaic.Shared.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Jobs;

/// <summary>
///     Warns the devices of the accounts whose scheduled downgrade renews within
///     <c>MOSAIC_SUBSCRIPTION_DOWNGRADE_WARNING_DAYS</c> while their data no longer fits the smaller plan (UC-73 AF-03,
///     FR-BL-07): <c>SubscriptionChanged</c>, its scheduled change saying how much to delete. At the renewal the smaller plan
///     applies anyway.
/// </summary>
/// <remarks>
///     Nothing is stored: <c>GET /api/subscription</c> shows the same warning, so a device offline now sees it when it next
///     reads the subscription, and running the job twice only warns twice. Nothing of an account is logged (NFR-10).
/// </remarks>
public sealed class DowngradeWarningJob(
    IAsyncReadOnlyRepository<Subscription, long> subscriptions,
    ILiveConnections liveConnections,
    SubscriptionSettings settings,
    TimeProvider clock,
    ILogger<DowngradeWarningJob> logger) : IDailyJob
{
    public string Name => "downgrade-warning";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var horizon = now + settings.DowngradeWarning;

        var scheduled = await subscriptions.Query()
            .Where(x => x.ScheduledPlan != null && x.Status == SubscriptionStatus.Active && x.ScheduledAt > now
                        && x.ScheduledAt <= horizon)
            .Select(x => new { Subscription = x, x.Account.PublicId, x.Account.StoredBytes })
            .ToListAsync(cancellationToken);

        var warned = 0;

        foreach (var row in scheduled)
        {
            if (SubscriptionView.ExcessBytes(row.Subscription, now, row.StoredBytes, settings.DowngradeWarning) is null)
            {
                continue;
            }

            await liveConnections.SubscriptionChangedAsync(row.PublicId,
                SubscriptionView.Of(row.Subscription, now, row.StoredBytes, settings.DowngradeWarning), cancellationToken);
            warned++;
        }

        logger.LogInformation("Warned {Warned} accounts that their data does not fit a scheduled downgrade", warned);
    }
}
