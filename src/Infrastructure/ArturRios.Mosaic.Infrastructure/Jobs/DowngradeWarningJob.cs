using ArturRios.Mosaic.Shared.Jobs;

namespace ArturRios.Mosaic.Infrastructure.Jobs;

/// <summary>
///     Warns the accounts whose scheduled downgrade renews within <c>MOSAIC_SUBSCRIPTION_DOWNGRADE_WARNING_DAYS</c>
///     while their vault is larger than the smaller plan allows. UC-73 (Change the plan), alternative flow AF-03,
///     gives it its body; until then it does nothing.
/// </summary>
public sealed class DowngradeWarningJob : IDailyJob
{
    public string Name => "downgrade-warning";

    public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
