using ArturRios.Mosaic.Shared.Jobs;

namespace ArturRios.Mosaic.Infrastructure.Jobs;

/// <summary>
///     Ends the subscriptions whose paid period is over without a renewal, so their accounts stop syncing and
///     their vault's retention period starts. UC-76 (End a subscription) gives it its body; until then it does
///     nothing.
/// </summary>
public sealed class SubscriptionEndJob : IDailyJob
{
    public string Name => "subscription-end";

    public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
