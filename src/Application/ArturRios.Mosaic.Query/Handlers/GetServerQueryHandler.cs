using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Output;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Says what this server offers (UC-71 step 3, AF-01; FR-BL-01, FR-BL-14): with payments, the plans of
///     <see cref="PlanCatalog" /> with their storage, item size and prices; without, no plans and the configured limits.
/// </summary>
/// <remarks>
///     It reads only the server's configuration: no database, and no call to Paddle, whose price identifiers stay in the
///     configuration and are never shown; with payments, the checkout page's public values are (UC-72). The answer is the
///     same for every caller.
/// </remarks>
public class GetServerQueryHandler(AccountLimits limits, PaddleCheckoutSettings checkout)
    : IQueryHandlerAsync<GetServerQuery, ServerQueryOutput>
{
    public Task<DataOutput<ServerQueryOutput?>> HandleAsync(GetServerQuery query,
        CancellationToken cancellationToken = default)
    {
        var server = limits.PaymentsEnabled
            ? new ServerQueryOutput
            {
                PaymentsEnabled = true,
                Plans = [.. PlanCatalog.All.Select(PlanOf)],
                Checkout = checkout.Enabled
                    ? new ServerCheckoutOutput { Environment = checkout.Environment, ClientToken = checkout.ClientToken }
                    : null
            }
            : new ServerQueryOutput
            {
                PaymentsEnabled = false,
                Limits = new ServerLimitsOutput
                {
                    QuotaBytes = limits.ConfiguredQuotaBytes,
                    ItemBytes = limits.ConfiguredItemBytes
                }
            };

        return Task.FromResult(DataOutput<ServerQueryOutput?>.New.WithData(server).WithMessage(ServerMessages.ServerRead));
    }

    private static ServerPlanOutput PlanOf(PlanTerms terms) => new()
    {
        Plan = terms.Plan.ToString(),
        StorageBytes = terms.StorageBytes,
        ItemBytes = terms.ItemBytes,
        Prices =
        [
            .. terms.Prices.Select(price => new ServerPlanPriceOutput
            {
                Period = price.Period.ToString(),
                UsdCents = price.UsdCents,
                BrlCents = price.BrlCents
            })
        ]
    };
}
