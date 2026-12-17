using ArturRios.Billing;
using ArturRios.Mosaic.Shared.Health;

namespace ArturRios.Mosaic.Infrastructure.Billing;

/// <summary>
///     Whether the payment provider answers, read through its price list, for <c>/internal/health</c> only and only with
///     payments on. Not required: while the provider is down the server is degraded, and syncing goes on.
/// </summary>
public sealed class BillingHealthCheck(IBillingProvider provider) : IServiceHealthCheck
{
    public string Name => "billing";

    public bool IsRequired => false;

    public async Task<string> CheckAsync(CancellationToken cancellationToken)
    {
        var prices = await provider.GetPricesAsync(cancellationToken);

        return prices.Outcome == BillingOutcomes.Ok ? HealthStatuses.Healthy : HealthStatuses.Unhealthy;
    }
}
