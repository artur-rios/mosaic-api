using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Output;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Runs the health checks side by side, each bounded by <see cref="CheckTimeout" />, and folds them into
///     the server's status: unhealthy when a required check is not healthy, degraded when only an optional one
///     is not, healthy otherwise (Operations &amp; Infrastructure Document §5.2). A failing Heimdall therefore
///     makes the server degraded, not unhealthy: signed-in devices keep syncing.
/// </summary>
/// <remarks>
///     A check that throws or overruns is unhealthy. Its exception goes to the log at Warning, with the check's
///     name, and never into the report, which says only the status words.
/// </remarks>
public class GetHealthReportQueryHandler(
    IEnumerable<IServiceHealthCheck> checks,
    TimeProvider clock,
    ILogger<GetHealthReportQueryHandler> logger) : IQueryHandlerAsync<GetHealthReportQuery, HealthReportQueryOutput>
{
    /// <summary>The most one check may take, whether or not it listens for cancellation.</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(3);

    public async Task<DataOutput<HealthReportQueryOutput?>> HandleAsync(
        GetHealthReportQuery query, CancellationToken cancellationToken = default)
    {
        var selected = checks.Where(check => check.IsRequired || query.IncludeOptional).ToList();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(CheckTimeout);

        var results = await Task.WhenAll(selected.Select(check => RunAsync(check, deadline.Token)));

        var status = Aggregate(selected.Zip(results, (check, result) => (check.IsRequired, result.Status)));

        return DataOutput<HealthReportQueryOutput?>.New.WithData(new HealthReportQueryOutput
        {
            Status = status,
            Checks = results
        });
    }

    /// <summary>The server's status from its checks' (see the class remarks).</summary>
    public static string Aggregate(IEnumerable<(bool IsRequired, string Status)> results)
    {
        var list = results.ToList();

        if (list.Any(result => result.IsRequired && result.Status != HealthStatuses.Healthy))
        {
            return HealthStatuses.Unhealthy;
        }

        return list.Any(result => result.Status != HealthStatuses.Healthy)
            ? HealthStatuses.Degraded
            : HealthStatuses.Healthy;
    }

    private async Task<HealthCheckEntry> RunAsync(IServiceHealthCheck check, CancellationToken deadline)
    {
        var started = clock.GetTimestamp();
        string status;

        try
        {
            // Task.Run so a check that blocks before its first await cannot hold the others up, and WaitAsync so
            // one that ignores the token still ends at the deadline.
            status = await Task.Run(() => check.CheckAsync(deadline), CancellationToken.None).WaitAsync(deadline);
        }
        catch (Exception exception)
        {
            logger.LogWarning("The {Check} health check failed: {Reason}", check.Name, exception.GetType().Name);
            status = HealthStatuses.Unhealthy;
        }

        return new HealthCheckEntry(check.Name, status, clock.GetElapsedTime(started));
    }
}
