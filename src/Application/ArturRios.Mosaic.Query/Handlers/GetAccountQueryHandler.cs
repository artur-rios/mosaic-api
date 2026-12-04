using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Returns the calling device's account details (UC-07 step 2, FR-AC-14): the identity's name and email as the
///     account last copied them from Heimdall, its creation date, its plan on a server that takes payments, and its stored
///     bytes against its quota. Only the account's own full devices read it: an agent device is refused (System
///     Requirements Document §7).
/// </summary>
/// <remarks>
///     <para>
///         A server without payments has no plans (FR-BL-14): there is no plan section, and the quota is the configured
///         one, or none. With payments the plan decides the quota; until subscriptions exist, no account has a plan.
///     </para>
///     <para>Nothing is logged: the details are personal data.</para>
/// </remarks>
public class GetAccountQueryHandler(IAsyncReadOnlyRepository<Account, long> accounts, AccountLimits limits)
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

        return output
            .WithData(new AccountQueryOutput
            {
                Name = account.Name,
                Email = account.Email,
                CreatedAt = account.CreatedAt,
                Plan = limits.PaymentsEnabled ? new AccountPlanOutput() : null,
                Storage = new AccountStorageOutput
                {
                    StoredBytes = account.StoredBytes,
                    QuotaBytes = limits.PaymentsEnabled ? null : limits.ConfiguredQuotaBytes
                }
            })
            .WithMessage(AccountMessages.AccountRead);
    }
}
