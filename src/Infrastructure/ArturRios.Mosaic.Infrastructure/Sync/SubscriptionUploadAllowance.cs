using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Sync;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Infrastructure.Sync;

/// <summary>
///     An account's <see cref="UploadAllowance" /> on the hosted server (FR-BL-02, UC-15 AF-10): its uploads are accepted
///     only while its subscription accepts them (<see cref="Subscription.AcceptsUploads" />: active, past due while Paddle
///     retries, or cancelled until the end of the period paid), within its plan's storage and item limits (System
///     Requirements Document §4.9.1). Without a subscription, or once it ended, nothing is accepted and there are no
///     limits to show.
/// </summary>
/// <remarks>A grant (UC-77) is a subscription too, and is held to its plan the same way.</remarks>
public sealed class SubscriptionUploadAllowance(
    IAsyncReadOnlyRepository<Subscription, long> subscriptions,
    TimeProvider clock) : IUploadAllowance
{
    public async Task<UploadAllowance> ForAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var subscription = await subscriptions.Query()
            .FirstOrDefaultAsync(x => x.Account.PublicId == accountId, cancellationToken);

        if (subscription is null || !subscription.AcceptsUploads(clock.GetUtcNow()))
        {
            return new UploadAllowance(false, true, null, null);
        }

        var terms = PlanCatalog.Of(subscription.Plan);

        return new UploadAllowance(true, true, terms.ItemBytes, terms.StorageBytes, subscription.Plan.ToString(),
            subscription.CurrentPeriodEndsAt, subscription.Source == SubscriptionSource.Grant);
    }
}
