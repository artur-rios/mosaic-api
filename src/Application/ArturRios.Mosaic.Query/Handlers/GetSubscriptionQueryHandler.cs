using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Returns the calling device's account's subscription, its scheduled change and its limits (System Requirements
///     Document §5.7): the subscription as <c>SubscriptionChanged</c> shows it, the first payment's time and the vault's
///     deletion date, and the limits its uploads are held to (<see cref="IUploadAllowance" />). Only the account's full
///     devices read it (§7).
/// </summary>
/// <remarks>Nothing of Paddle's is returned: not its identifiers, nor anything of a payment but its time.</remarks>
public class GetSubscriptionQueryHandler(
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<Subscription, long> subscriptions,
    IUploadAllowance allowances,
    SubscriptionSettings settings,
    TimeProvider clock)
    : IQueryHandlerAsync<GetSubscriptionQuery, SubscriptionQueryOutput>
{
    public async Task<DataOutput<SubscriptionQueryOutput?>> HandleAsync(GetSubscriptionQuery query,
        CancellationToken cancellationToken = default)
    {
        var output = DataOutput<SubscriptionQueryOutput?>.New;

        if (query.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("subscription");

            return output.WithError(SubscriptionMessages.AgentDeviceRefused);
        }

        var account = await accounts.Query()
            .FirstOrDefaultAsync(x => x.PublicId == query.AccountId, cancellationToken);

        if (account is null)
        {
            return output.WithError(AccountMessages.AccountNotFound);
        }

        var subscription = await subscriptions.Query()
            .FirstOrDefaultAsync(x => x.AccountId == account.Id, cancellationToken);
        var allowance = await allowances.ForAccountAsync(query.AccountId, cancellationToken);
        var now = clock.GetUtcNow();

        return output
            .WithData(new SubscriptionQueryOutput
            {
                PaymentsEnabled = allowance.PaymentsEnabled,
                Subscription = subscription is null
                    ? null
                    : SubscriptionView.Of(subscription, now, account.StoredBytes, settings.DowngradeWarning),
                FirstPaidAt = subscription?.FirstPaidAt,
                VaultDeletesAt = Subscription.VaultDeletionDate(account, subscription, now, settings.VaultRetention),
                VaultDeletedAt = account.VaultDeletedAt,
                Limits = new SubscriptionLimitsOutput
                {
                    StoredBytes = account.StoredBytes,
                    QuotaBytes = allowance.QuotaBytes,
                    ItemBytes = allowance.ItemBytes
                }
            })
            .WithMessage(SubscriptionMessages.SubscriptionRead);
    }
}
