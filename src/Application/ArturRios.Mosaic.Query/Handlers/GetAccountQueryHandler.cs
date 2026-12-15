using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Returns the calling device's account details (UC-07 step 2, FR-AC-14): the identity's name and email as the
///     account last copied them from Heimdall, its creation date, its plan on a server that takes payments, its stored
///     bytes against its quota, and its item limit. Only the account's own full devices read it: an agent device is
///     refused (System Requirements Document §7).
/// </summary>
/// <remarks>
///     <para>
///         The quota and the item limit are the account's <see cref="UploadAllowance" />, the very limits its uploads are
///         held to (UC-15), so a device can refuse a file too large before copying it (UC-23 AF-01). A server without
///         payments has no plans (FR-BL-14): there is no plan section, and the limits are the configured ones, or none.
///         With payments the subscription's plan decides them, and the plan section names it and when it renews or
///         ends; without a subscription that accepts uploads, there is no plan, and both limits are <see langword="null" />.
///     </para>
///     <para>Nothing is logged: the details are personal data.</para>
/// </remarks>
public class GetAccountQueryHandler(IAsyncReadOnlyRepository<Account, long> accounts, IUploadAllowance allowances)
    : IQueryHandlerAsync<GetAccountQuery, AccountQueryOutput>
{
    public async Task<DataOutput<AccountQueryOutput?>> HandleAsync(GetAccountQuery query,
        CancellationToken cancellationToken = default)
    {
        var output = DataOutput<AccountQueryOutput?>.New;

        if (query.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("account");

            return output.WithError(AccountMessages.AgentDeviceRefused);
        }

        var account = await accounts.Query()
            .Where(x => x.PublicId == query.AccountId)
            .Select(x => new { x.Name, x.Email, x.CreatedAt, x.StoredBytes })
            .FirstOrDefaultAsync(cancellationToken);

        if (account is null)
        {
            return output.WithError(AccountMessages.AccountNotFound);
        }

        var allowance = await allowances.ForAccountAsync(query.AccountId, cancellationToken);

        return output
            .WithData(new AccountQueryOutput
            {
                Name = account.Name,
                Email = account.Email,
                CreatedAt = account.CreatedAt,
                Plan = allowance.PaymentsEnabled
                    ? new AccountPlanOutput
                    {
                        Plan = allowance.Plan,
                        RenewsAt = allowance.RenewsAt,
                        Granted = allowance.Granted
                    }
                    : null,
                Storage = new AccountStorageOutput
                {
                    StoredBytes = account.StoredBytes,
                    QuotaBytes = allowance.QuotaBytes,
                    ItemBytes = allowance.ItemBytes
                }
            })
            .WithMessage(AccountMessages.AccountRead);
    }
}
