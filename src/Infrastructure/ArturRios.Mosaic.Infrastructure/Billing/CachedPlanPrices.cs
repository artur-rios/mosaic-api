using ArturRios.Billing;
using ArturRios.Mosaic.Shared.Billing;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Billing;

/// <summary>
///     <see cref="IPlanPrices" /> with payments on: the payment provider's prices, read at most once an hour and kept in
///     memory (BR-62). When the provider cannot be read, the last prices read are served, and it is tried again a minute
///     later at the earliest, so a page of plans never waits on a provider that is down.
/// </summary>
/// <remarks>Only the prices of the plans the server sells are kept: their plan code and cycle name a plan and period.</remarks>
public sealed class CachedPlanPrices(IBillingProvider provider, TimeProvider clock, ILogger<CachedPlanPrices> logger)
    : IPlanPrices, IDisposable
{
    /// <summary>How long prices read are served before the provider is read again.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>How long after a failed read the provider is read again.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private IReadOnlyList<PlanPrice> _prices = [];
    private DateTimeOffset? _nextReadAt;

    public async Task<IReadOnlyList<PlanPrice>> GetAsync(CancellationToken cancellationToken)
    {
        if (_nextReadAt is { } due && clock.GetUtcNow() < due)
        {
            return _prices;
        }

        await _lock.WaitAsync(cancellationToken);

        try
        {
            // Another caller may have read them while this one waited.
            if (_nextReadAt is { } read && clock.GetUtcNow() < read)
            {
                return _prices;
            }

            // Not the caller's token: the read serves every caller after it.
            var answer = await provider.GetPricesAsync(CancellationToken.None);

            if (answer is { Outcome: BillingOutcomes.Ok, Value: { } prices })
            {
                _prices = [.. prices.Select(Of).OfType<PlanPrice>()];
                _nextReadAt = clock.GetUtcNow() + Lifetime;
            }
            else
            {
                logger.LogWarning("Could not read the provider's prices ({Outcome}): the last ones read are served",
                    answer.Outcome);
                _nextReadAt = clock.GetUtcNow() + RetryAfter;
            }

            return _prices;
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Dispose() => _lock.Dispose();

    /// <summary>The price of a plan the server sells; <see langword="null" /> for anything else.</summary>
    private static PlanPrice? Of(Price price) => BillingPlans.ChoiceOf(price.Code, price.Cycle) is { } choice
        ? new PlanPrice(choice,
        [
            .. price.Amounts.OrderBy(amount => amount.CurrencyCode, StringComparer.Ordinal)
                .Select(amount => new PriceAmountView(amount.CurrencyCode, amount.Amount))
        ])
        : null;
}

/// <summary><see cref="IPlanPrices" /> without payments: the server sells nothing.</summary>
public sealed class NoPlanPrices : IPlanPrices
{
    public Task<IReadOnlyList<PlanPrice>> GetAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PlanPrice>>([]);
}
