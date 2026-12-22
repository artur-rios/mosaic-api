using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Output;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Says what this server offers (UC-71 step 3, AF-01; FR-BL-01, FR-BL-14): with payments, the plans of
///     <see cref="PlanCatalog" /> with their storage, item size and prices; without, no plans and the configured limits.
/// </summary>
/// <remarks>
///     It reads no database. The prices are the payment provider's catalogue's, read through <see cref="IPlanPrices" />'
///     cache, never its price identifiers; a plan shows none while they could not be read yet. The answer is the same
///     for every caller.
/// </remarks>
public class GetServerQueryHandler(AccountLimits limits, IPlanPrices prices)
    : IQueryHandlerAsync<GetServerQuery, ServerQueryOutput>
{
    public async Task<DataOutput<ServerQueryOutput?>> HandleAsync(GetServerQuery query,
        CancellationToken cancellationToken = default)
    {
        ServerQueryOutput server;

        if (limits.PaymentsEnabled)
        {
            var listed = await prices.GetAsync(cancellationToken);

            server = new ServerQueryOutput
            {
                PaymentsEnabled = true,
                Plans = [.. PlanCatalog.All.Select(terms => PlanOf(terms, listed))]
            };
        }
        else
        {
            server = new ServerQueryOutput
            {
                PaymentsEnabled = false,
                Limits = new ServerLimitsOutput
                {
                    QuotaBytes = limits.ConfiguredQuotaBytes,
                    ItemBytes = limits.ConfiguredItemBytes
                }
            };
        }

        return DataOutput<ServerQueryOutput?>.New.WithData(server).WithMessage(ServerMessages.ServerRead);
    }

    private static ServerPlanOutput PlanOf(PlanTerms terms, IReadOnlyList<PlanPrice> prices) => new()
    {
        Plan = terms.Plan.ToString(),
        StorageBytes = terms.StorageBytes,
        ItemBytes = terms.ItemBytes,
        Prices =
        [
            .. prices.Where(price => price.Choice.Plan == terms.Plan)
                .OrderBy(price => price.Choice.Period)
                .Select(PlanPriceOutput.Of)
        ]
    };
}
